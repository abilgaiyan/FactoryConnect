using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using Microsoft.Data.SqlClient;
using static FactoryConnect.Persistence.SqlServer.ContainmentRetainedState;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Read-only format dispatch and complete retained publication verification in the reader's transaction.</summary>
internal static class SqlContainmentVerifiedRead
{
    internal sealed record Publication(IReadOnlyList<OperationalMetricProjection> Projections,
        IReadOnlySet<OperationalMetricEvaluationKey> LatestKeys);

    // Identity selects a stable isolation contract, never grants historical authority or selects another processor.
    internal static bool IsContainmentIdentity(OperationalMetricProjectionProcessorId processor)
    {
        var parts = processor.Value.Split(':');
        return parts.Length == 3 && Guid.TryParse(parts[1], out var machine) && machine != Guid.Empty &&
            processor == AvailabilityContainmentV1.ProjectionProcessorId(new MachineId(machine));
    }

    // null means a legacy/absent exact processor. Format 2 never falls back after failed verification.
    internal static async Task<Publication?> TryReadAsync(SqlConnection connection, SqlTransaction transaction,
        OperationalMetricProjectionProcessorId processor, CancellationToken token)
    {
        if (IsContainmentIdentity(processor))
        {
            SqlContainmentHistoricalContributionReader.RequireStableTransaction(connection, transaction);
            await SqlServerOperationalMetricProjectionProcessorGate.AcquireAsync(connection, transaction, processor,
                OperationalMetricProjectionProcessorGateMode.Shared, token);
        }
        using var verificationTiming = OperationalMetricReportingDiagnostics.Source.StartActivity("containment.publication.verify");
        verificationTiming?.SetTag("processor.id", processor.Value);
        await using (var schema = Command("SELECT COL_LENGTH('dbo.OperationalMetricProjectionProcessor','PublicationFormatVersion');"))
            if (await schema.ExecuteScalarAsync(token) is null or DBNull)
            {
                if (IsContainmentIdentity(processor)) throw Integrity("Containment schema is absent.");
                return null; // Existing V1 fixtures/contracts can precede migration 021.
            }
        var headers = await Query("""
            SELECT OperationalMetricProjectionProcessorRowId,ProcessorKey,ProcessorKeyBinary,PublicationFormatVersion,EvaluationPolicyId
            FROM dbo.OperationalMetricProjectionProcessor WHERE ProcessorKeyBinary=@Key;
            """, key: StringOrderKeyV2Codec.Encode(processor.Value));
        if (headers.Count == 0) return null;
        var header = headers.Single();
        if (!Equal(header["ProcessorKey"], processor.Value) || !Equal(header["ProcessorKeyBinary"], StringOrderKeyV2Codec.Encode(processor.Value)))
            throw Integrity("Exact processor identity is contradictory.");
        var format = (short)header["PublicationFormatVersion"]!;
        if (format == 1 && header["EvaluationPolicyId"] is null && !IsContainmentIdentity(processor)) return null;
        if (format != 2 || !Equal(header["EvaluationPolicyId"], AvailabilityContainmentV1.PolicyId) || !IsContainmentIdentity(processor))
            throw Integrity("Unsupported or contradictory processor publication format/policy.");
        SqlContainmentHistoricalContributionReader.RequireStableTransaction(connection, transaction);
        var id = (long)header["OperationalMetricProjectionProcessorRowId"]!;
        using var inventoryTiming = OperationalMetricReportingDiagnostics.Source.StartActivity("containment.publication.inventory.read");
        var source = await TimedInventoryRead("containment.publication.checkpoint.read",
            () => SqlServerOperationalMetricProjectionCommitTransaction.ReadCheckpointHeaderAsync(connection, transaction, processor, token));
        var retained = await TimedInventoryRead("containment.publication.retained.read",
            () => ReadRetainedProjections(id),
            rows => rows.Count);
        var manifest = await TimedInventoryRead("containment.publication.manifest.read",
            async () => (await Query("SELECT OperationalMetricProjectionRowId FROM dbo.OperationalMetricProjectionManifest WHERE OperationalMetricProjectionProcessorRowId=@P ORDER BY OperationalMetricProjectionRowId;", id))
                .Select(r => (long)r["OperationalMetricProjectionRowId"]!).ToArray(),
            rows => rows.Length);
        var inventory = await TimedInventoryRead("containment.publication.archive.inventory.read",
            () => Query("SELECT ResultId,SourceRevisionPosition FROM dbo.OperationalMetricPublicationResultArchive WHERE OperationalMetricProjectionProcessorRowId=@P ORDER BY ResultId;", id),
            rows => rows.Count);
        inventoryTiming?.SetTag("retained.result.count", retained.Count);
        inventoryTiming?.SetTag("archive.inventory.count", inventory.Count);
        inventoryTiming?.SetTag("manifest.result.count", manifest.Length);
        inventoryTiming?.Dispose();
        if (source is null)
        {
            if (retained.Count != 0 || manifest.Length != 0 || inventory.Count != 0) throw Integrity("Publication state exists without its checkpoint.");
            return new Publication([], new HashSet<OperationalMetricEvaluationKey>());
        }
        if (processor != AvailabilityContainmentV1.ProjectionProcessorId(source.StreamId.MachineId)) throw Integrity("Containment identity does not bind the exact source machine.");
        if (retained.Count == 0) throw Integrity("Published checkpoint has no retained rows.");
        var latest = retained.Where(r => Equal(r["SourceRevisionPosition"], (decimal)source.Position.Value))
            .Select(r => (long)r["OperationalMetricProjectionRowId"]!).Order().ToArray();
        if (latest.Length == 0 || !latest.SequenceEqual(manifest)) throw Integrity("Latest manifest does not exactly cover its checkpoint.");
        var latestArchiveIds = inventory.Where(r => Equal(r["SourceRevisionPosition"], (decimal)source.Position.Value)).Select(r => Convert.ToHexString((byte[])r["ResultId"]!)).Order(StringComparer.Ordinal);
        var latestRetainedIds = retained.Where(r => manifest.Contains((long)r["OperationalMetricProjectionRowId"]!)).Select(r => r["ContainmentResultId"] is byte[] bytes ? Convert.ToHexString(bytes) : throw Integrity("Retained result binding is absent.")).Order(StringComparer.Ordinal);
        if (!latestArchiveIds.SequenceEqual(latestRetainedIds) || inventory.Any(r => (decimal)r["SourceRevisionPosition"]! > (decimal)source.Position.Value))
            throw Integrity("Archive inventory contradicts the reporting checkpoint.");
        var referenceTimeReads = new SqlContainmentReportingReferenceTimeScope(connection, transaction);
        var historicalReads = new SqlContainmentHistoricalReadScope(connection, transaction, referenceTimeReads);
        // Verify archives in exact-cut batches. Preflight each retained row and its evidence
        // before accepting any reconstructed projection; the batch verifier still checks
        // every archive, witness and historical result in this same Serializable transaction.
        var retainedResults = new List<(long RowId, ReadOnlyMemory<byte> Payload, ContainmentArchiveBatch.Result Result,
            MetricAggregationCheckpoint Cut, Dictionary<string, object?> Row)>();
        var manifestSet = manifest.ToHashSet();
        var retainedRowIds = retained.Select(r => (long)r["OperationalMetricProjectionRowId"]!).ToHashSet();
        // Load retained archive payloads and evidence once per processor, then preserve
        // the existing independent canonical checks for every retained result.
        using var bulkTiming = OperationalMetricReportingDiagnostics.Source.StartActivity("containment.publication.retained.bulk-read");
        // Only retained projections require payload reconstruction. Keep the independent
        // full archive metadata inventory above for checkpoint and latest-cut validation.
        // Join by the immutable result ID and processor so an unrelated processor's
        // archive cannot satisfy a retained binding.
        var archiveRows = await TimedBulkRead("containment.publication.retained.bulk-read.archive-payloads", """
            SELECT a.ResultId,a.ResultPayload
            FROM dbo.OperationalMetricProjection p
            INNER JOIN dbo.OperationalMetricPublicationResultArchive a
                ON a.ResultId=p.ContainmentResultId
               AND a.OperationalMetricProjectionProcessorRowId=p.OperationalMetricProjectionProcessorRowId
            WHERE p.OperationalMetricProjectionProcessorRowId=@P;
            """, id);
        var archivesById = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var archive in archiveRows)
        {
            if (archive["ResultId"] is not byte[] archiveId || archive["ResultPayload"] is not byte[] archivePayload ||
                !archivesById.TryAdd(Convert.ToHexString(archiveId), archivePayload))
                throw Integrity("Retained archive payload inventory is contradictory.");
        }
        var evidenceRows = await TimedBulkRead("containment.publication.retained.bulk-read.evidence", """
            SELECT e.* FROM dbo.OperationalMetricProjectionEvidence e
            INNER JOIN dbo.OperationalMetricProjection p ON p.OperationalMetricProjectionRowId=e.OperationalMetricProjectionRowId
            WHERE p.OperationalMetricProjectionProcessorRowId=@P;
            """, id);
        // SQL ORDER BY on wide evidence rows can block for a memory grant even
        // when the result set is small. Re-establish the canonical order in memory
        // before positional comparison with ContainmentRetainedState.Evidence().
        // These are SQL tinyint/int fields, so numeric ordering is unambiguous.
        var evidenceByRow = evidenceRows.GroupBy(r => (long)r["OperationalMetricProjectionRowId"]!)
            .ToDictionary(g => g.Key, g => g
                .OrderBy(r => (byte)r["EvidenceKind"]!)
                .ThenBy(r => (int)r["EvidenceOrdinal"]!)
                .ToList());
        bulkTiming?.SetTag("archive.payload.count", archivesById.Count);
        bulkTiming?.SetTag("retained.result.count", retained.Count);
        bulkTiming?.SetTag("evidence.row.count", evidenceRows.Count);
        bulkTiming?.Dispose();
        using var retainedTiming = OperationalMetricReportingDiagnostics.Source.StartActivity("containment.publication.retained.preflight");
        retainedTiming?.SetTag("retained.result.count", retained.Count);
        foreach (var row in retained)
        {
            token.ThrowIfCancellationRequested();
            var rowId = (long)row["OperationalMetricProjectionRowId"]!;
            if (row["ContainmentResultId"] is not byte[] resultId) throw Integrity("Retained format-2 result binding is absent.");
            if (!archivesById.TryGetValue(Convert.ToHexString(resultId), out var bytes))
                throw Integrity("Retained immutable archive is missing.");
            ContainmentArchiveBatch batch;
            try { batch = ContainmentArchiveBatch.Preflight([(ReadOnlyMemory<byte>)bytes]); }
            catch (InvalidDataException error) { throw new ContainmentHistoricalIntegrityException("Malformed retained result archive.", error); }
            var result = batch.Results[0];
            if (!result.Id.AsSpan().SequenceEqual(resultId) || batch.Processor != processor || batch.Cut.ProcessorId != source.AggregationProcessorId ||
                batch.Cut.StreamId != source.StreamId || batch.Cut.Position > source.Position)
                throw Integrity("Retained archive identity/source/cut contradicts exact processor binding.");
            Projection(id, result).Match(row);
            var expectedEvidence = Evidence(rowId, result.Document);
            var observedEvidence = evidenceByRow.TryGetValue(rowId, out var evidenceForRow)
                ? evidenceForRow : new List<Dictionary<string, object?>>();
            if (expectedEvidence.Length != observedEvidence.Count) throw Integrity("Retained evidence inventory differs from canonical evidence.");
            for (var i = 0; i < expectedEvidence.Length; i++) expectedEvidence[i].Match(observedEvidence[i]);
            retainedResults.Add((rowId, bytes, result, batch.Cut, row));
        }

        // The immutable archive inventory can include superseded historical results
        // no longer represented by retained projection rows. Each retained row must
        // still resolve to its exact archive; do not require equal inventory sizes.
        if (evidenceByRow.Keys.Any(rowId => !retainedRowIds.Contains(rowId)))
            throw Integrity("Retained archive or evidence inventory contains unexpected rows.");
        retainedTiming?.SetTag("preflight.result.count", retainedResults.Count);
        retainedTiming?.Dispose();
        using var archiveTiming = OperationalMetricReportingDiagnostics.Source.StartActivity("containment.publication.archive.verify");
        var verifiedById = new Dictionary<string, SqlContainmentArchiveTransaction.VerifiedProjectionHandoff>(StringComparer.Ordinal);
        foreach (var cutGroup in retainedResults.GroupBy(static item => item.Cut).OrderBy(static group => group.Key.Position.Value))
        {
            token.ThrowIfCancellationRequested();
            using var cutTiming = OperationalMetricReportingDiagnostics.Source.StartActivity("containment.publication.archive.cut.verify");
            cutTiming?.SetTag("archive.cut.result.count", cutGroup.Count());
            cutTiming?.SetTag("archive.cut.source.position", cutGroup.Key.Position.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var handoffs = await SqlContainmentArchiveTransaction.VerifyExistingAsync(
                connection, transaction, cutGroup.Select(static item => item.Payload).ToArray(), token, historicalReads);
            if (handoffs.Count != cutGroup.Count()) throw Integrity("Retained result verification returned an unexpected handoff inventory.");
            // The verifier returns projections in canonical evaluation-key order.
            var ordered = ContainmentArchiveBatch.Preflight(cutGroup.Select(static item => item.Payload).ToArray());
            for (var i = 0; i < ordered.Results.Count; i++)
                if (!verifiedById.TryAdd(Convert.ToHexString(ordered.Results[i].Id), handoffs[i]))
                    throw Integrity("Duplicate retained result archive identity.");
            cutTiming?.Dispose();
        }

        archiveTiming?.Dispose();
        using var materializeTiming = OperationalMetricReportingDiagnostics.Source.StartActivity("containment.publication.projections.materialize");
        var projections = new List<OperationalMetricProjection>();
        var latestKeys = new HashSet<OperationalMetricEvaluationKey>();
        var seenKeys = new HashSet<OperationalMetricEvaluationKey>();
        foreach (var item in retainedResults)
        {
            token.ThrowIfCancellationRequested();
            var result = item.Result;
            if (!verifiedById.TryGetValue(Convert.ToHexString(result.Id), out var handoff))
                throw Integrity("Retained result verification is incomplete.");
            var verified = handoff.Read(connection, transaction, result.Id, result.Document.Key, item.Cut, token);
            if (!OperationalMetricDependencySnapshotV2Codec.Encode(verified.Document).AsSpan().SequenceEqual(item.Payload.Span))
                throw Integrity("Historical reconstruction differs from retained canonical result.");
            if (!seenKeys.Add(verified.Projection.Key)) throw Integrity("Duplicate retained evaluation identity.");
            var core = verified.Projection;
            var metadata = new OperationalMetricPublicationMetadata(2, AvailabilityContainmentV1.PolicyId,
                Convert.ToHexString(result.Id), item.Row["ConflictWitnessId"] is byte[] witnessId ? Convert.ToHexString(witnessId) : null);
            projections.Add(new OperationalMetricProjection(core.ProcessorId, core.Key, core.Status, core.Value, core.Unit,
                core.ReasonCode, core.ReasonOperandName, core.SourceRevision, core.OperandEvidence, core.DependencyEvidence,
                core.AvailabilityScopeConflictEvidence, core.EvaluationPolicyId, metadata));
            if (manifestSet.Contains(item.RowId)) latestKeys.Add(verified.Projection.Key);
        }
        materializeTiming?.Dispose();
        verificationTiming?.SetTag("RootReconstructionInvocations", historicalReads.RootReconstructionInvocations);
        verificationTiming?.SetTag("ReferenceTimeAuthorityValidationExecutions", referenceTimeReads.ReferenceTimeAuthorityValidationExecutions);
        verificationTiming?.SetTag("ReferenceTimeAuthorityCacheHits", referenceTimeReads.CacheHits);
        verificationTiming?.SetTag("ReferenceTimePeriodEvaluations", referenceTimeReads.PeriodEvaluations);
        verificationTiming?.SetTag("ReferenceTimeEvidenceContract", SqlContainmentReferenceTimeAuthorityValidator.EvidenceContract);
        verificationTiming?.SetTag("retained.result.count", retained.Count);
        verificationTiming?.SetTag("verification.completed", true);
        return new Publication(projections.AsReadOnly(), latestKeys);

        // Diagnostic split of the existing retained SELECT * path: no change to SQL or row values.
        async Task<List<Dictionary<string, object?>>> ReadRetainedProjections(long processorId)
        {
            await using var command = Command("SELECT * FROM dbo.OperationalMetricProjection WHERE OperationalMetricProjectionProcessorRowId=@P;");
            command.Parameters.AddWithValue("@P", processorId);
            SqlDataReader reader;
            using (OperationalMetricReportingDiagnostics.Source.StartActivity("containment.publication.retained.execute"))
                reader = await command.ExecuteReaderAsync(token);
            await using (reader)
            {
                var rows = new List<Dictionary<string, object?>>();
                using (var materialize = OperationalMetricReportingDiagnostics.Source.StartActivity("containment.publication.retained.materialize"))
                {
                    while (await reader.ReadAsync(token))
                    {
                        var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                        for (var i = 0; i < reader.FieldCount; i++)
                            row.Add(reader.GetName(i), reader.IsDBNull(i) ? null : reader.GetValue(i));
                        rows.Add(row);
                    }
                    materialize?.SetTag("result.count", rows.Count);
                }
                return rows;
            }
        }

        async Task<T> TimedInventoryRead<T>(string stage, Func<Task<T>> read, Func<T, int>? rowCount = null)
        {
            using var timing = OperationalMetricReportingDiagnostics.Source.StartActivity(stage);
            var value = await read();
            if (rowCount is not null) timing?.SetTag("result.count", rowCount(value));
            return value;
        }

        async Task<List<Dictionary<string, object?>>> TimedBulkRead(string stage, string sql, long processorId)
        {
            await using var command = Command(sql);
            command.Parameters.AddWithValue("@P", processorId);
            SqlDataReader reader;
            using (OperationalMetricReportingDiagnostics.Source.StartActivity(stage + ".execute"))
                reader = await command.ExecuteReaderAsync(token);
            await using (reader)
            {
                var rows = new List<Dictionary<string, object?>>();
                using (var timing = OperationalMetricReportingDiagnostics.Source.StartActivity(stage + ".materialize"))
                {
                    while (await reader.ReadAsync(token))
                    {
                        var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                        for (var i = 0; i < reader.FieldCount; i++)
                            row.Add(reader.GetName(i), reader.IsDBNull(i) ? null : reader.GetValue(i));
                        rows.Add(row);
                    }
                    timing?.SetTag("result.count", rows.Count);
                }
                return rows;
            }
        }

        SqlCommand Command(string sql) { var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql; return command; }
        async Task<List<Dictionary<string, object?>>> Query(string sql, long? processorId = null, byte[]? key = null, byte[]? result = null, long? row = null)
        {
            await using var command = Command(sql);
            if (processorId is not null) command.Parameters.AddWithValue("@P", processorId.Value);
            if (key is not null) command.Parameters.Add("@Key", SqlDbType.VarBinary, StringOrderKeyV2Codec.MaximumEncodedLength).Value = key;
            if (result is not null) command.Parameters.Add("@Result", SqlDbType.Binary, 32).Value = result;
            if (row is not null) command.Parameters.AddWithValue("@Row", row.Value);
            return await Read(command, token);
        }
    }
    // Qualification-only candidate. Never used by production reporting or publication.
    internal static async Task<byte[]?> ReadPublishedCandidateAsync(SqlConnection connection,
        SqlTransaction transaction, OperationalMetricProjectionProcessorId processor,
        OperationalMetricEvaluationKey key, CancellationToken token)
    {
        var results = await ReadPublishedCandidatesAsync(connection, transaction, processor, [key], token);
        return results.GetValueOrDefault(key);
    }

    // Bounded exact-key batches; the caller supplies the requested period/metric identities.
    internal static async Task<IReadOnlyDictionary<OperationalMetricEvaluationKey, byte[]>> ReadPublishedCandidatesAsync(
        SqlConnection connection, SqlTransaction transaction, OperationalMetricProjectionProcessorId processor,
        IReadOnlyList<OperationalMetricEvaluationKey> keys, CancellationToken token, bool requireCurrentMembership = false)
    {
        SqlContainmentHistoricalContributionReader.RequireStableTransaction(connection, transaction);
        if (!IsContainmentIdentity(processor) || keys.Any(key => processor != AvailabilityContainmentV1.ProjectionProcessorId(key.MachineId)))
            throw Integrity("Candidate requires an exact containment machine identity.");
        await SqlServerOperationalMetricProjectionProcessorGate.AcquireAsync(connection, transaction, processor,
            OperationalMetricProjectionProcessorGateMode.Shared, token);
        var output = new Dictionary<OperationalMetricEvaluationKey, byte[]>();
        var source = await SqlServerOperationalMetricProjectionCommitTransaction.ReadCheckpointHeaderAsync(connection, transaction, processor, token);
        if (requireCurrentMembership)
            await ValidateCandidateCurrentMembershipAsync(connection, transaction, processor,
                source is null ? null : source.Position.Value, token);
        foreach (var chunk in keys.Distinct().Chunk(128))
        {
            token.ThrowIfCancellationRequested();
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.Add("@Processor", SqlDbType.VarBinary, StringOrderKeyV2Codec.MaximumEncodedLength).Value =
                StringOrderKeyV2Codec.Encode(processor.Value);
            var names = new List<string>();
            for (var i = 0; i < chunk.Length; i++)
            {
                var name = "@Hash" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                names.Add(name);
                command.Parameters.Add(name, SqlDbType.Binary, 32).Value = OperationalMetricEvaluationKeyV1Codec.ComputeHash(
                    OperationalMetricEvaluationKeyV1Codec.Encode(chunk[i]));
            }
            var selection = " FROM dbo.OperationalMetricProjectionProcessor pp INNER JOIN dbo.OperationalMetricProjection p " +
                "ON p.OperationalMetricProjectionProcessorRowId=pp.OperationalMetricProjectionProcessorRowId ";
            var predicate = " WHERE pp.ProcessorKeyBinary=@Processor AND p.EvaluationKeyHash IN (" + string.Join(",", names) + ");";
            command.CommandText = "SELECT p.*, a.ResultPayload AS CandidatePayload" + selection +
                "LEFT JOIN dbo.OperationalMetricPublicationResultArchive a ON a.ResultId=p.ContainmentResultId " +
                "AND a.OperationalMetricProjectionProcessorRowId=p.OperationalMetricProjectionProcessorRowId" + predicate;
            var rows = await Read(command, token);
            command.CommandText = "SELECT e.*" + selection +
                "INNER JOIN dbo.OperationalMetricProjectionEvidence e ON e.OperationalMetricProjectionRowId=p.OperationalMetricProjectionRowId" + predicate;
            var evidenceByRow = (await Read(command, token)).GroupBy(r => (long)r["OperationalMetricProjectionRowId"]!)
                .ToDictionary(g => g.Key, g => g.OrderBy(r => (byte)r["EvidenceKind"]!).ThenBy(r => (int)r["EvidenceOrdinal"]!).ToArray());
            var requested = chunk.ToHashSet();
            if (requireCurrentMembership)
            {
                // Check latest immutable archive identity for every requested key,
                // including keys missing from the retained projection. Only narrow
                // archive metadata is returned, never historical payloads.
                command.CommandText = """
                    WITH SelectedArchive AS
                    (
                        SELECT a.ResultId, a.EvaluationKeyHash, a.EvaluationKeyBinary,
                               a.SourceRevisionPosition,
                               ROW_NUMBER() OVER (PARTITION BY a.EvaluationKeyHash
                                   ORDER BY a.SourceRevisionPosition DESC) AS ArchiveRank
                        FROM dbo.OperationalMetricProjectionProcessor pp
                        JOIN dbo.OperationalMetricPublicationResultArchive a
                          ON a.OperationalMetricProjectionProcessorRowId=pp.OperationalMetricProjectionProcessorRowId
                        WHERE pp.ProcessorKeyBinary=@Processor AND a.EvaluationKeyHash IN (
                    """ + string.Join(",", names) + ")) SELECT ResultId,EvaluationKeyHash,EvaluationKeyBinary,SourceRevisionPosition FROM SelectedArchive WHERE ArchiveRank=1;";
                var latest = await Read(command, token);
                var byHash = latest.ToDictionary(row => Convert.ToHexString((byte[])row["EvaluationKeyHash"]!), StringComparer.Ordinal);
                var retainedByHash = rows.ToDictionary(row => Convert.ToHexString((byte[])row["EvaluationKeyHash"]!), StringComparer.Ordinal);
                foreach (var key in chunk)
                {
                    token.ThrowIfCancellationRequested();
                    var canonical = OperationalMetricEvaluationKeyV1Codec.Encode(key);
                    var hash = Convert.ToHexString(OperationalMetricEvaluationKeyV1Codec.ComputeHash(canonical));
                    var archived = byHash.GetValueOrDefault(hash);
                    var retainedRow = retainedByHash.GetValueOrDefault(hash);
                    if (archived is null && retainedRow is null) continue;
                    if (archived is null || retainedRow is null ||
                        !Equal(archived["EvaluationKeyBinary"], canonical) ||
                        !Equal(retainedRow["EvaluationKeyBinary"], canonical) ||
                        !Equal(archived["ResultId"], retainedRow["ContainmentResultId"]) ||
                        !Equal(archived["SourceRevisionPosition"], retainedRow["SourceRevisionPosition"]))
                        throw Integrity("Requested candidate differs from its latest immutable archive identity.");
                }
            }
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                if (row["CandidatePayload"] is not byte[] payload || row["ContainmentResultId"] is not byte[] resultId)
                    throw Integrity("Candidate archive binding is missing.");
                var batch = ContainmentArchiveBatch.Preflight([(ReadOnlyMemory<byte>)payload]);
                var result = batch.Results[0];
                if (source is null || batch.Processor != processor || !requested.Contains(result.Document.Key) ||
                    !result.Id.AsSpan().SequenceEqual(resultId) || batch.Cut.ProcessorId != source.AggregationProcessorId ||
                    batch.Cut.StreamId != source.StreamId || batch.Cut.Position > source.Position)
                    throw Integrity("Candidate archive contradicts the requested identity or checkpoint.");
                var id = (long)row["OperationalMetricProjectionProcessorRowId"]!;
                row.Remove("CandidatePayload");
                Projection(id, result).Match(row);
                var rowId = (long)row["OperationalMetricProjectionRowId"]!;
                var evidence = evidenceByRow.GetValueOrDefault(rowId) ?? [];
                var expected = Evidence(rowId, result.Document);
                if (expected.Length != evidence.Length) throw Integrity("Candidate evidence inventory differs from canonical evidence.");
                for (var i = 0; i < expected.Length; i++) expected[i].Match(evidence[i]);
                if (!output.TryAdd(result.Document.Key, payload)) throw Integrity("Duplicate candidate evaluation identity.");
            }
        }
        return output;
    }

    // Current membership is still a synchronous requirement. Compare narrow
    // checkpoint/manifest/archive identities, not historical evidence payloads.
    private static async Task ValidateCandidateCurrentMembershipAsync(SqlConnection connection,
        SqlTransaction transaction, OperationalMetricProjectionProcessorId processor,
        ulong? checkpoint, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.Add("@Processor", SqlDbType.VarBinary, StringOrderKeyV2Codec.MaximumEncodedLength).Value =
            StringOrderKeyV2Codec.Encode(processor.Value);
        var position = command.Parameters.Add("@Position", SqlDbType.Decimal);
        position.Precision = 20;
        position.Scale = 0;
        position.Value = checkpoint is { } value ? (decimal)value : DBNull.Value;
        command.CommandText = """
            DECLARE @P bigint;
            SELECT @P=OperationalMetricProjectionProcessorRowId
            FROM dbo.OperationalMetricProjectionProcessor WHERE ProcessorKeyBinary=@Processor;
            SELECT CASE WHEN
                (@Position IS NULL AND (
                    EXISTS (SELECT 1 FROM dbo.OperationalMetricProjection WHERE OperationalMetricProjectionProcessorRowId=@P)
                    OR EXISTS (SELECT 1 FROM dbo.OperationalMetricProjectionManifest WHERE OperationalMetricProjectionProcessorRowId=@P)
                    OR EXISTS (SELECT 1 FROM dbo.OperationalMetricPublicationResultArchive WHERE OperationalMetricProjectionProcessorRowId=@P)))
                OR (@Position IS NOT NULL AND (
                    NOT EXISTS (SELECT 1 FROM dbo.OperationalMetricProjectionManifest WHERE OperationalMetricProjectionProcessorRowId=@P)
                    OR EXISTS (SELECT 1 FROM dbo.OperationalMetricProjection WHERE OperationalMetricProjectionProcessorRowId=@P AND SourceRevisionPosition>@Position)
                    OR EXISTS (SELECT 1 FROM dbo.OperationalMetricPublicationResultArchive WHERE OperationalMetricProjectionProcessorRowId=@P AND SourceRevisionPosition>@Position)
                    OR EXISTS (
                        SELECT OperationalMetricProjectionRowId FROM dbo.OperationalMetricProjection
                        WHERE OperationalMetricProjectionProcessorRowId=@P AND SourceRevisionPosition=@Position
                        EXCEPT
                        SELECT OperationalMetricProjectionRowId FROM dbo.OperationalMetricProjectionManifest WHERE OperationalMetricProjectionProcessorRowId=@P)
                    OR EXISTS (
                        SELECT OperationalMetricProjectionRowId FROM dbo.OperationalMetricProjectionManifest WHERE OperationalMetricProjectionProcessorRowId=@P
                        EXCEPT
                        SELECT OperationalMetricProjectionRowId FROM dbo.OperationalMetricProjection
                        WHERE OperationalMetricProjectionProcessorRowId=@P AND SourceRevisionPosition=@Position)
                    OR EXISTS (
                        SELECT ResultId FROM dbo.OperationalMetricPublicationResultArchive
                        WHERE OperationalMetricProjectionProcessorRowId=@P AND SourceRevisionPosition=@Position
                        EXCEPT
                        SELECT ContainmentResultId FROM dbo.OperationalMetricProjection
                        WHERE OperationalMetricProjectionProcessorRowId=@P AND SourceRevisionPosition=@Position)
                    OR EXISTS (
                        SELECT ContainmentResultId FROM dbo.OperationalMetricProjection
                        WHERE OperationalMetricProjectionProcessorRowId=@P AND SourceRevisionPosition=@Position
                        EXCEPT
                        SELECT ResultId FROM dbo.OperationalMetricPublicationResultArchive
                        WHERE OperationalMetricProjectionProcessorRowId=@P AND SourceRevisionPosition=@Position)
                )) THEN 1 ELSE 0 END;
            """;
        if (await command.ExecuteScalarAsync(token) is not int result || result != 0)
            throw Integrity("Candidate checkpoint, manifest or latest archive membership is contradictory.");
    }

    // Qualification-only: a durable result status is not proof of complete
    // current publication membership, nor a substitute for full historical verification.
    internal sealed record StatusAwarePublishedCandidate(
        PublishedCandidateDetail Detail, HistoricalVerificationIdentity Identity,
        HistoricalVerificationStatus VerificationStatus);

    internal static async Task<IReadOnlyList<StatusAwarePublishedCandidate>> ReadStatusAwarePublishedCandidatesAsync(
        SqlConnection connection, SqlTransaction transaction, OperationalMetricProjectionProcessorId processor,
        IReadOnlyList<OperationalMetricEvaluationKey> keys, CancellationToken token)
    {
        SqlContainmentHistoricalContributionReader.RequireStableTransaction(connection, transaction);
        token.ThrowIfCancellationRequested();
        if (keys.Count == 0) return [];
        var payloads = await ReadPublishedCandidatesAsync(connection, transaction, processor, keys, token,
            requireCurrentMembership: true);
        var details = MaterializePublishedCandidateDetails(processor, payloads, token);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var identities = details.Select(detail => new HistoricalVerificationIdentity(processor,
            detail.Summary.SourceRevision, detail.Summary.PublicationMetadata!, contract)).ToArray();
        var statuses = await SqlServerHistoricalVerificationAttemptStore.ReadBoundStatusesAsync(
            connection, transaction, identities, contract, token);
        var output = new List<StatusAwarePublishedCandidate>(details.Count);
        for (var index = 0; index < details.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            output.Add(new(details[index], identities[index], statuses[identities[index]]));
        }
        return output.AsReadOnly();
    }

    // Independently compare the latest immutable slot for every processor key.
    // Archive keys have no date columns; processor-wide metadata validation also
    // detects missing older rows before a retained-row window can hide them.
    private static async Task ValidateWindowArchiveMembershipAsync(SqlConnection connection,
        SqlTransaction transaction, OperationalMetricProjectionProcessorId processor, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.Add("@Processor", SqlDbType.VarBinary, StringOrderKeyV2Codec.MaximumEncodedLength).Value =
            StringOrderKeyV2Codec.Encode(processor.Value);
        command.CommandText = """
            DECLARE @P bigint;
            SELECT @P=OperationalMetricProjectionProcessorRowId
            FROM dbo.OperationalMetricProjectionProcessor WHERE ProcessorKeyBinary=@Processor;
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM dbo.OperationalMetricProjectionProcessor
                WHERE OperationalMetricProjectionProcessorRowId=@P
                  AND (PublicationFormatVersion<>2 OR EvaluationPolicyId IS NULL
                       OR EvaluationPolicyId<>N'availability-scope-containment/1'))
            OR EXISTS (
                SELECT 1 FROM dbo.OperationalMetricPublicationResultArchive a
                WHERE a.OperationalMetricProjectionProcessorRowId=@P
                  AND NOT EXISTS (
                    SELECT 1 FROM dbo.OperationalMetricPublicationResultArchive newer
                    WHERE newer.OperationalMetricProjectionProcessorRowId=@P
                      AND newer.EvaluationKeyHash=a.EvaluationKeyHash
                      AND newer.SourceRevisionPosition>a.SourceRevisionPosition)
                  AND NOT EXISTS (
                    SELECT 1 FROM dbo.OperationalMetricProjection p
                    WHERE p.OperationalMetricProjectionProcessorRowId=@P
                      AND p.EvaluationKeyHash=a.EvaluationKeyHash
                      AND p.EvaluationKeyBinary=a.EvaluationKeyBinary
                      AND p.ContainmentResultId=a.ResultId
                      AND p.SourceRevisionPosition=a.SourceRevisionPosition))
            OR EXISTS (
                SELECT 1 FROM dbo.OperationalMetricProjection p
                WHERE p.OperationalMetricProjectionProcessorRowId=@P
                  AND NOT EXISTS (
                    SELECT 1 FROM dbo.OperationalMetricPublicationResultArchive a
                    WHERE a.OperationalMetricProjectionProcessorRowId=@P
                      AND a.EvaluationKeyHash=p.EvaluationKeyHash
                      AND a.EvaluationKeyBinary=p.EvaluationKeyBinary
                      AND a.ResultId=p.ContainmentResultId
                      AND a.SourceRevisionPosition=p.SourceRevisionPosition))
            THEN 1 ELSE 0 END;
            """;
        if (await command.ExecuteScalarAsync(token) is not int result || result != 0)
            throw Integrity("Candidate window archive membership is contradictory.");
    }

    // Qualification-only window selection. Shift windows select by UTC start, not overlap.
    internal static Task<IReadOnlyDictionary<OperationalMetricEvaluationKey, byte[]>> ReadPublishedDayWindowAsync(
        SqlConnection connection, SqlTransaction transaction, OperationalMetricProjectionProcessorId processor,
        DateOnly fromInclusive, DateOnly toExclusive, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(toExclusive, fromInclusive);
        return ReadPublishedWindowAsync(connection, transaction, processor,
            "p.PeriodKind=2 AND p.ProductionBusinessDate>=@From AND p.ProductionBusinessDate<@To",
            new SqlParameter("@From", SqlDbType.Date) { Value = fromInclusive.ToDateTime(TimeOnly.MinValue) },
            new SqlParameter("@To", SqlDbType.Date) { Value = toExclusive.ToDateTime(TimeOnly.MinValue) },
            key => key.PeriodId is OperationalMetricPeriodId.ProductionDay day &&
                day.ProductionDayId.BusinessDate >= fromInclusive && day.ProductionDayId.BusinessDate < toExclusive, token);
    }

    internal static Task<IReadOnlyDictionary<OperationalMetricEvaluationKey, byte[]>> ReadPublishedShiftWindowAsync(
        SqlConnection connection, SqlTransaction transaction, OperationalMetricProjectionProcessorId processor,
        DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(toExclusive, fromInclusive);
        return ReadPublishedWindowAsync(connection, transaction, processor,
            "p.PeriodKind=1 AND p.ShiftStartsAtUtc>=@From AND p.ShiftStartsAtUtc<@To",
            new SqlParameter("@From", SqlDbType.DateTimeOffset) { Value = fromInclusive.ToUniversalTime() },
            new SqlParameter("@To", SqlDbType.DateTimeOffset) { Value = toExclusive.ToUniversalTime() },
            key => key.PeriodId is OperationalMetricPeriodId.Shift shift &&
                shift.ShiftOccurrenceId.StartsAtUtc >= fromInclusive && shift.ShiftOccurrenceId.StartsAtUtc < toExclusive, token);
    }

    private static async Task<IReadOnlyDictionary<OperationalMetricEvaluationKey, byte[]>> ReadPublishedWindowAsync(
        SqlConnection connection, SqlTransaction transaction, OperationalMetricProjectionProcessorId processor,
        string periodPredicate, SqlParameter from, SqlParameter to,
        Func<OperationalMetricEvaluationKey, bool> matches, CancellationToken token)
    {
        SqlContainmentHistoricalContributionReader.RequireStableTransaction(connection, transaction);
        if (!IsContainmentIdentity(processor)) throw Integrity("Candidate requires an exact containment identity.");
        await SqlServerOperationalMetricProjectionProcessorGate.AcquireAsync(connection, transaction, processor,
            OperationalMetricProjectionProcessorGateMode.Shared, token);
        await ValidateWindowArchiveMembershipAsync(connection, transaction, processor, token);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT p.OperationalMetricProjectionRowId,p.ContainmentResultId,a.ResultPayload " +
            "FROM dbo.OperationalMetricProjectionProcessor pp INNER JOIN dbo.OperationalMetricProjection p " +
            "ON p.OperationalMetricProjectionProcessorRowId=pp.OperationalMetricProjectionProcessorRowId " +
            "LEFT JOIN dbo.OperationalMetricPublicationResultArchive a ON a.ResultId=p.ContainmentResultId " +
            "AND a.OperationalMetricProjectionProcessorRowId=p.OperationalMetricProjectionProcessorRowId " +
            "WHERE pp.ProcessorKeyBinary=@Processor AND " + periodPredicate + ";";
        command.Parameters.Add("@Processor", SqlDbType.VarBinary, StringOrderKeyV2Codec.MaximumEncodedLength).Value =
            StringOrderKeyV2Codec.Encode(processor.Value);
        command.Parameters.Add(from);
        command.Parameters.Add(to);
        var selected = new Dictionary<OperationalMetricEvaluationKey, byte[]>();
        foreach (var row in await Read(command, token))
        {
            token.ThrowIfCancellationRequested();
            if (row["ResultPayload"] is not byte[] payload || row["ContainmentResultId"] is not byte[] resultId)
                throw Integrity("Candidate window archive binding is missing.");
            var batch = ContainmentArchiveBatch.Preflight([(ReadOnlyMemory<byte>)payload]);
            var result = batch.Results[0];
            if (batch.Processor != processor || !matches(result.Document.Key) ||
                !result.Id.AsSpan().SequenceEqual(resultId) || !selected.TryAdd(result.Document.Key, payload))
                throw Integrity("Candidate window identity is contradictory.");
        }
        var verified = await ReadPublishedCandidatesAsync(connection, transaction, processor, selected.Keys.ToArray(), token,
            requireCurrentMembership: true);
        if (verified.Count != selected.Count || selected.Any(pair => !verified.TryGetValue(pair.Key, out var payload) ||
            !payload.AsSpan().SequenceEqual(pair.Value)))
            throw Integrity("Candidate window differs from exact-key retrieval.");
        return verified;
    }

    // Qualification only: provenance is not a new historical membership proof.
    internal static IReadOnlyList<OperationalMetricProjectionSummary> MaterializePublishedCandidateSummaries(
        OperationalMetricProjectionProcessorId processor,
        IReadOnlyDictionary<OperationalMetricEvaluationKey, byte[]> payloads, CancellationToken token)
    {
        var summaries = new List<OperationalMetricProjectionSummary>(payloads.Count);
        foreach (var (key, payload) in payloads)
        {
            token.ThrowIfCancellationRequested();
            var batch = ContainmentArchiveBatch.Preflight([(ReadOnlyMemory<byte>)payload]);
            var result = batch.Results[0];
            var document = result.Document;
            if (document.ProcessorId != processor || document.Key != key)
                throw Integrity("Candidate summary identity is contradictory.");
            var metadata = new OperationalMetricPublicationMetadata(2, AvailabilityContainmentV1.PolicyId,
                Convert.ToHexString(result.Id), document.Witness is { } witness
                    ? Convert.ToHexString(OperationalMetricContainmentIdentity.ComputeWitnessId(
                        OperationalMetricConflictWitnessV1Codec.Encode(witness))) : null);
            summaries.Add(new OperationalMetricProjectionSummary(processor, key, document.Status, document.Value,
                document.Unit, document.ReasonCode, document.ReasonOperandName, document.SourceRevision, metadata));
        }
        return summaries.AsReadOnly();
    }

    // The caller has already validated complete window membership in this transaction.
    internal static async Task<IReadOnlyList<OperationalMetricProjectionSummary>> BindWindowVerificationStatusesAsync(
        SqlConnection connection, SqlTransaction transaction, OperationalMetricProjectionProcessorId processor,
        IReadOnlyList<OperationalMetricProjectionSummary> summaries, CancellationToken token)
    {
        SqlContainmentHistoricalContributionReader.RequireStableTransaction(connection, transaction);
        token.ThrowIfCancellationRequested();
        if (summaries.Count == 0) return [];
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var identities = summaries.Select(summary => new HistoricalVerificationIdentity(processor,
            summary.SourceRevision, summary.PublicationMetadata!, contract)).ToArray();
        var statuses = await SqlServerHistoricalVerificationAttemptStore.ReadBoundStatusesAsync(
            connection, transaction, identities, contract, token);
        var output = new List<OperationalMetricProjectionSummary>(summaries.Count);
        for (var index = 0; index < summaries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var status = statuses[identities[index]];
            if (status == HistoricalVerificationStatus.Invalid)
                throw Integrity("Reporting window contains an invalid historical verification result.");
            output.Add(summaries[index] with
            {
                HistoricalVerification = status,
                HistoricalVerificationContract = identities[index].VerificationContract
            });
        }
        return output.AsReadOnly();
    }

    // Qualification-only detail. Keep published claims distinct from a verified projection.
    internal sealed record PublishedCandidateDetail(
        OperationalMetricProjectionSummary Summary, ContainmentResultDocument Evidence);

    internal static IReadOnlyList<PublishedCandidateDetail> MaterializePublishedCandidateDetails(
        OperationalMetricProjectionProcessorId processor,
        IReadOnlyDictionary<OperationalMetricEvaluationKey, byte[]> payloads, CancellationToken token)
    {
        var details = new List<PublishedCandidateDetail>(payloads.Count);
        foreach (var (key, payload) in payloads)
        {
            token.ThrowIfCancellationRequested();
            var result = ContainmentArchiveBatch.Preflight([(ReadOnlyMemory<byte>)payload]).Results[0];
            var document = result.Document;
            if (document.ProcessorId != processor || document.Key != key)
                throw Integrity("Candidate detail identity is contradictory.");
            var metadata = new OperationalMetricPublicationMetadata(2, AvailabilityContainmentV1.PolicyId,
                Convert.ToHexString(result.Id), document.Witness is { } witness
                    ? Convert.ToHexString(OperationalMetricContainmentIdentity.ComputeWitnessId(
                        OperationalMetricConflictWitnessV1Codec.Encode(witness))) : null);
            details.Add(new PublishedCandidateDetail(new OperationalMetricProjectionSummary(processor, key,
                document.Status, document.Value, document.Unit, document.ReasonCode, document.ReasonOperandName,
                document.SourceRevision, metadata), document));
        }
        return details.AsReadOnly();
    }

    // Candidate only: qualification of published claims, not historical authority verification.
    internal static AggregateOeeOperands? MaterializePublishedCandidateOperands(
        ShiftOperationalMetricReport report, IReadOnlyList<PublishedCandidateDetail> details,
        bool requireExactDependencies)
    {
        var period = new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId);
        var evidence = new Dictionary<OperationalMetricEvaluationKey, AggregateOeeMetricEvidence>();
        foreach (var detail in details)
        {
            var document = detail.Evidence;
            if (document.ProcessorId != report.ProcessorId || document.Key.MachineId != report.MachineId ||
                document.Key.PeriodId != period || document.Key.ContextKey != report.ContextKey ||
                !evidence.TryAdd(document.Key, ToAggregateEvidence(document)))
                throw Integrity("Candidate aggregate evidence has foreign or duplicate identity.");
        }
        return AggregateOeeOperandQualification.Materialize(report, evidence, requireExactDependencies);
    }

    internal static AggregateOeeMetricEvidence ToAggregateEvidence(ContainmentResultDocument document) =>
        new(document.ProcessorId, document.Key, document.SourceRevision, document.Status, document.Value,
            document.Unit, document.ReasonCode, document.ReasonOperandName, document.Components,
            document.Dependencies.Select(d => new AggregateOeeDependencyEvidence(d.OperandName,
                new AggregateOeeMetricEvidence(d.Result.ProcessorId, d.Result.Key, d.Result.SourceRevision,
                    d.Result.Status, d.Result.Value, d.Result.Unit, d.Result.ReasonCode,
                    d.Result.ReasonOperandName, d.Result.Components, []))).ToArray());

    private static ContainmentHistoricalIntegrityException Integrity(string message) => new(message);
}
