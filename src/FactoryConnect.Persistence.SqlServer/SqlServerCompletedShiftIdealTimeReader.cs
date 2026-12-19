using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Read frozen completion operands linked to an accepted publication.
// This is not itself a canonical reference-time fact writer.
public sealed class SqlServerCompletedShiftIdealTimeReader(string connectionString)
{
    public sealed record Evidence(Guid PublicationId, Guid CompletionRevisionId,
        long ProducedQuantity, decimal IdealCycleSeconds, decimal IdealProductionSeconds,
        long GoodQuantity, long RejectedQuantity)
    {
        public string? ProductionOrder { get; init; }
        public string? PartNumber { get; init; }
        public string? Operation { get; init; }
    }

    public async Task<Evidence?> ReadAsync(Guid publicationId, CancellationToken cancellationToken = default)
    {
        if (publicationId == Guid.Empty) throw new ArgumentException("Publication identity required.", nameof(publicationId));
        return await ReadCoreAsync(publicationId, null, cancellationToken);
    }

    public async Task<Evidence?> ReadForShiftAsync(Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc, CancellationToken cancellationToken = default)
    {
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 || startsAtUtc.Offset != TimeSpan.Zero ||
            endsAtUtc.Offset != TimeSpan.Zero || endsAtUtc <= startsAtUtc)
            throw new ArgumentException("Invalid exact shift occurrence.");
        return await ReadCoreAsync(null, new ShiftScope(machineId, assignmentId, shiftId, startsAtUtc, endsAtUtc), cancellationToken);
    }

    /// <summary>Completion, canonical quantity, and its matching frozen standard outcome at an exact pair of cuts.</summary>
    public sealed record ReferenceTimeEvidence(Evidence Completion, ProductionDayId ProductionDayId,
        ProductionReferenceTimePublicationCut Cut);

    /// <summary>Bind a current frozen completion to its exact canonical quantity source at an
    /// immutable aggregation cut. This is not proof of reference-time or full OEE qualification.</summary>
    public async Task<Evidence?> ReadAtAggregationCutAsync(MetricAggregationCheckpoint checkpoint,
        MachineId machineId, ShiftOccurrenceId occurrence, CancellationToken cancellationToken = default)
    {
        var proof = await ReadMatchingQuantityAsync(checkpoint, machineId, occurrence, cancellationToken);
        if (proof is null) return null;
        return await StillCurrentAsync(proof.Completion, machineId, occurrence, cancellationToken)
            ? proof.Completion : null;
    }

    /// <summary>Require the completed canonical reference-time transition and the particular
    /// frozen supervisor standard, not merely an equal calculated duration.</summary>
    public async Task<ReferenceTimeEvidence?> ReadAtReferenceTimeCutAsync(MetricAggregationCheckpoint checkpoint,
        MachineId machineId, ShiftOccurrenceId occurrence, CancellationToken cancellationToken = default)
    {
        var proof = await ReadMatchingQuantityAsync(checkpoint, machineId, occurrence, cancellationToken);
        if (proof is null) return null;

        var transition = await new SqlServerProductionReferenceTimePublicationTransitionStore(connectionString)
            .ReadAsync(checkpoint.ProcessorId, checkpoint.Position, cancellationToken);
        if (transition is not { IsCompleted: true, CompletedReferenceTimeRevision: { } revision } || revision.Value == 0)
            return null;

        var source = proof.Source;
        var quantity = source.Evidence;
        var published = await new SqlServerProductionReferenceTimeOutcomeStore(connectionString)
            .ReadAtRevisionAsync(checkpoint.ProcessorId, revision, cancellationToken, [quantity.Id]);
        if (published.Count != 1) return null;
        if (!MatchesOutcome(proof, occurrence, published[0])) return null;

        // The current completion can change while reading the immutable paired cut.
        if (!await StillCurrentAsync(proof.Completion, machineId, occurrence, cancellationToken))
            return null;
        return new ReferenceTimeEvidence(proof.Completion, source.ProductionDayId,
            new ProductionReferenceTimePublicationCut(checkpoint, revision));
    }

    private static bool MatchesOutcome(QuantityProof proof, ShiftOccurrenceId occurrence,
        PublishedProductionReferenceTimeOutcome published)
    {
        var source = proof.Source;
        var quantity = source.Evidence;
        var outcome = published.Resolution;
        return !(outcome.Status != ProductionReferenceTimeResolutionStatus.Resolved ||
            outcome.SourceQuantityEvidenceId != quantity.Id ||
            outcome.CompanyId != quantity.CompanyId || outcome.SiteId != quantity.SiteId ||
            outcome.MachineId != quantity.MachineId || outcome.PartId != quantity.PartId ||
            outcome.OperationId != quantity.OperationId || outcome.ShiftOccurrenceId != occurrence ||
            outcome.ProductionDayId != source.ProductionDayId || outcome.OccurredAtUtc != quantity.OccurredAtUtc ||
            outcome.ProducedUnits != quantity.PartCountIncrement ||
            outcome.SelectedStandardVersionId != quantity.Id.Value ||
            outcome.SelectedStandardSourceReference != quantity.Id.Value ||
            outcome.IdealDurationSeconds != proof.Completion.IdealProductionSeconds);
    }

    internal sealed record ReferenceTimeRequest(MetricAggregationCheckpoint Checkpoint,
        MachineId Machine, ShiftOccurrenceId Occurrence);

    internal Task<IReadOnlyList<ReferenceTimeEvidence?>> ReadAtReferenceTimeCutsAsync(
        IReadOnlyList<ReferenceTimeRequest> requests, CancellationToken cancellationToken = default)
        => ReadAtReferenceTimeCutsAsync(requests, null, cancellationToken);

    internal async Task<IReadOnlyList<ReferenceTimeEvidence?>> ReadAtReferenceTimeCutsAsync(
        IReadOnlyList<ReferenceTimeRequest> requests,
        Func<int, CancellationToken, Task>? beforeRevalidation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new ReferenceTimeEvidence?[requests.Count];
        var proofs = new QuantityProof?[requests.Count];
        var revisions = new ProductionReferenceTimeAuthorityRevision?[requests.Count];
        foreach (var request in requests)
        {
            ArgumentNullException.ThrowIfNull(request.Checkpoint);
            ArgumentNullException.ThrowIfNull(request.Occurrence);
            if (request.Checkpoint.StreamId.MachineId != request.Machine)
                throw new ArgumentException("Source-cut machine must match the aggregation checkpoint stream machine.", nameof(requests));
        }
        IReadOnlyList<Evidence?> frozen;
        using (OperationalMetricReportingDiagnostics.Source.StartActivity("completion.frozen.read"))
        {
            frozen = await ReadForShiftsAsync(requests.Select(r => (r.Machine, r.Occurrence)).ToArray(), cancellationToken);
        }
        var inventory = new SqlServerMetricAggregationStore(connectionString);
        var indices = Enumerable.Range(0, requests.Count).Where(i => frozen[i] is not null).ToArray();
        using (OperationalMetricReportingDiagnostics.Source.StartActivity("completion.quantity.read"))
        {
            foreach (var group in indices.GroupBy(i => (requests[i].Checkpoint, requests[i].Machine)))
            {
                var members = group.ToArray();
                var cuts = await inventory.ReadProductionQuantityShiftCutsAsync(group.Key.Checkpoint, group.Key.Machine,
                    members.Select(i => requests[i].Occurrence).ToArray(), cancellationToken);
                for (var j = 0; j < members.Length; j++)
                {
                    var i = members[j];
                    proofs[i] = MatchQuantity(frozen[i]!, requests[i].Machine, requests[i].Occurrence, cuts[j]);
                }
            }
        }
        var transitions = new SqlServerProductionReferenceTimePublicationTransitionStore(connectionString);
        using (OperationalMetricReportingDiagnostics.Source.StartActivity("completion.transition.read"))
        {
            foreach (var group in indices.Where(i => proofs[i] is not null).GroupBy(i => requests[i].Checkpoint.ProcessorId))
            {
                var members = group.ToArray();
                var cuts = await transitions.ReadManyAsync(group.Key,
                    members.Select(i => requests[i].Checkpoint.Position).ToArray(), cancellationToken);
                for (var j = 0; j < members.Length; j++)
                    if (cuts[j] is { IsCompleted: true, CompletedReferenceTimeRevision: { } revision } && revision.Value != 0)
                        revisions[members[j]] = revision;
            }
        }
        var eligible = indices.Where(i => revisions[i] is not null).ToArray();
        IReadOnlyList<PublishedProductionReferenceTimeOutcome?> outcomes;
        using (OperationalMetricReportingDiagnostics.Source.StartActivity("completion.outcome.read"))
        {
            outcomes = await new SqlServerProductionReferenceTimeOutcomeStore(connectionString).ReadManyAsync(
                eligible.Select(i => new SqlServerProductionReferenceTimeOutcomeStore.OutcomeRequest(
                    requests[i].Checkpoint.ProcessorId, (revisions[i] ?? throw new InvalidOperationException("Missing qualified reference-time revision.")), proofs[i]!.Source.Evidence.Id)).ToArray(), cancellationToken);
        }
        var matched = eligible.Where((i, j) => outcomes[j] is { } outcome &&
            MatchesOutcome(proofs[i]!, requests[i].Occurrence, outcome)).ToArray();
        // Optional per-call synchronization seam for deterministic integration testing.
        if (beforeRevalidation is not null)
            await beforeRevalidation(matched.Length, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<Evidence?> current;
        using (OperationalMetricReportingDiagnostics.Source.StartActivity("completion.revalidation.read"))
        {
            current = await ReadForShiftsAsync(matched.Select(i => (requests[i].Machine, requests[i].Occurrence)).ToArray(), cancellationToken);
        }
        for (var j = 0; j < matched.Length; j++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var i = matched[j];
            var proof = proofs[i]!;
            if (proof.Completion == current[j])
                results[i] = new ReferenceTimeEvidence(proof.Completion, proof.Source.ProductionDayId,
                    new ProductionReferenceTimePublicationCut(requests[i].Checkpoint, (revisions[i] ?? throw new InvalidOperationException("Missing qualified reference-time revision."))));
        }
        return results;
    }

    private sealed record QuantityProof(Evidence Completion, ProductionQuantitySourceEntry Source);

    private async Task<QuantityProof?> ReadMatchingQuantityAsync(MetricAggregationCheckpoint checkpoint,
        MachineId machineId, ShiftOccurrenceId occurrence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(occurrence);
        if (checkpoint.StreamId.MachineId != machineId)
            throw new ArgumentException("Source-cut machine must match the aggregation checkpoint stream machine.", nameof(machineId));

        var frozen = await ReadForShiftAsync(machineId.Value, occurrence.ShiftScheduleAssignmentId.Value,
            occurrence.ShiftId.Value, occurrence.StartsAtUtc, occurrence.EndsAtUtc, cancellationToken);
        if (frozen is null) return null;
        var cut = await new SqlServerProductionQuantitySourceInventoryReader(connectionString)
            .ReadAsync(checkpoint, machineId, occurrence, cancellationToken);
        return MatchQuantity(frozen, machineId, occurrence, cut);
    }

    private static QuantityProof? MatchQuantity(Evidence frozen, MachineId machineId,
        ShiftOccurrenceId occurrence, ProductionQuantitySourceCut cut)
    {
        if (cut.Sources.Count != 1) return null;
        var source = cut.Sources[0];
        var quantity = source.Evidence;
        if (source.ShiftOccurrenceId != occurrence ||
            quantity.Id.Value != $"supervisor-publication:{frozen.PublicationId:D}" ||
            quantity.MachineId != machineId || quantity.SiteId != occurrence.SiteId ||
            quantity.OccurredAtUtc != occurrence.EndsAtUtc.AddTicks(-1) ||
            quantity.ProductionOrderId?.Value != frozen.ProductionOrder ||
            quantity.PartId?.Value != frozen.PartNumber || quantity.OperationId?.Value != frozen.Operation ||
            quantity.PartCountIncrement != frozen.ProducedQuantity || quantity.GoodQuantity != frozen.GoodQuantity ||
            quantity.RejectedQuantity != frozen.RejectedQuantity)
            return null;
        return new QuantityProof(frozen, source);
    }

    private async Task<bool> StillCurrentAsync(Evidence frozen, MachineId machineId,
        ShiftOccurrenceId occurrence, CancellationToken cancellationToken) =>
        frozen == await ReadForShiftAsync(machineId.Value, occurrence.ShiftScheduleAssignmentId.Value,
            occurrence.ShiftId.Value, occurrence.StartsAtUtc, occurrence.EndsAtUtc, cancellationToken);

    /// <summary>Read current frozen completion evidence in input order, including missing and duplicate requests.</summary>
    public async Task<IReadOnlyList<Evidence?>> ReadForShiftsAsync(
        IReadOnlyList<(MachineId Machine, ShiftOccurrenceId Occurrence)> requests,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new Evidence?[requests.Count];
        if (requests.Count == 0) return results;
        foreach (var (machine, occurrence) in requests)
        {
            ArgumentNullException.ThrowIfNull(occurrence);
            if (machine.Value == Guid.Empty || string.IsNullOrWhiteSpace(occurrence.ShiftScheduleAssignmentId.Value) ||
                occurrence.ShiftScheduleAssignmentId.Value.Length > 200 || string.IsNullOrWhiteSpace(occurrence.ShiftId.Value) ||
                occurrence.ShiftId.Value.Length > 200 || occurrence.StartsAtUtc.Offset != TimeSpan.Zero ||
                occurrence.EndsAtUtc.Offset != TimeSpan.Zero || occurrence.EndsAtUtc <= occurrence.StartsAtUtc)
                throw new ArgumentException("Invalid exact shift occurrence.", nameof(requests));
        }
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        for (var offset = 0; offset < requests.Count; offset += 128)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(128, requests.Count - offset);
            await using var command = connection.CreateCommand();
            command.Parameters.Add("@supervisorAuthority", SqlDbType.NVarChar, 200).Value = SqlServerSupervisorAuthoritativePublicationWriter.Authority;
            var rows = new string[count];
            for (var i = 0; i < count; i++)
            {
                var (machine, occurrence) = requests[offset + i];
                rows[i] = $"({i}, @machine{i}, @assignment{i}, @shift{i}, @starts{i}, @ends{i})";
                command.Parameters.Add($"@machine{i}", SqlDbType.UniqueIdentifier).Value = machine.Value;
                command.Parameters.Add($"@assignment{i}", SqlDbType.NVarChar, 200).Value = occurrence.ShiftScheduleAssignmentId.Value;
                command.Parameters.Add($"@shift{i}", SqlDbType.NVarChar, 200).Value = occurrence.ShiftId.Value;
                command.Parameters.Add($"@starts{i}", SqlDbType.DateTimeOffset).Value = occurrence.StartsAtUtc;
                command.Parameters.Add($"@ends{i}", SqlDbType.DateTimeOffset).Value = occurrence.EndsAtUtc;
            }
            var scoped = CompletionSelect.TrimEnd().TrimEnd(';')
                .Replace("@publication IS NOT NULL", "1 = 0", StringComparison.Ordinal)
                .Replace("p.PublicationId = @publication", "1 = 0", StringComparison.Ordinal)
                .Replace("@publication IS NULL", "1 = 1", StringComparison.Ordinal)
                .Replace("@machine", "req.Machine", StringComparison.Ordinal)
                .Replace("@assignment", "req.Assignment", StringComparison.Ordinal)
                .Replace("@shift", "req.ShiftKey", StringComparison.Ordinal)
                .Replace("@starts", "req.Starts", StringComparison.Ordinal)
                .Replace("@ends", "req.Ends", StringComparison.Ordinal);
            command.CommandText = "SELECT evidence.*, req.Ordinal FROM (VALUES " + string.Join(", ", rows) +
                ") req(Ordinal, Machine, Assignment, ShiftKey, Starts, Ends) CROSS APPLY (" + scoped + ") evidence;";
            var seen = new bool[count];
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var index = reader.GetInt32(9);
                if (index < 0 || index >= count) throw new InvalidDataException("Invalid completion batch ordinal.");
                results[offset + index] = seen[index] ? null : MaterializeEvidence(reader);
                seen[index] = true;
            }
        }
        return results;
    }

    private sealed record ShiftScope(Guid MachineId, string AssignmentId, string ShiftId, DateTimeOffset Starts, DateTimeOffset Ends);

    private const string CompletionSelect = """
            SELECT h.CompletionRevisionId, p.AcceptedProducedQuantity, s.IdealCycleSeconds, s.GoodQuantity, s.RejectedQuantity, p.PublicationId,
                p.ProductionOrder, p.PartNumber, p.Operation
            FROM dbo.SupervisorAcceptedShiftProduction p
            JOIN dbo.SupervisorAcceptedShiftProductionSource ps ON ps.PublicationId = p.PublicationId
            JOIN dbo.SupervisorProductionQualificationReceipt q ON q.ReceiptId = ps.ReceiptId
            JOIN dbo.SupervisorShiftCompletion h ON h.MachineId = p.MachineId
                AND h.ShiftScheduleAssignmentId = p.ShiftScheduleAssignmentId
                AND h.ShiftId = p.ShiftId AND h.ShiftStartsAtUtc = p.ShiftStartsAtUtc
                AND h.ShiftEndsAtUtc = p.ShiftEndsAtUtc
            JOIN dbo.SupervisorCompletionEvidence s ON s.CompletionRevisionId = h.CompletionRevisionId
                AND s.EvidenceId = q.EvidenceId AND s.GoodQuantity = q.GoodQuantity
                AND s.RejectedQuantity = q.RejectedQuantity
            JOIN dbo.SupervisorProductionEntry e ON e.EntryId = s.EntryId
                AND e.MachineId = h.MachineId AND e.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                AND e.ShiftId = h.ShiftId AND e.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                AND e.ShiftEndsAtUtc = h.ShiftEndsAtUtc
            LEFT JOIN dbo.SupervisorProductionEntryRevision r ON r.EntryId = e.EntryId AND r.RevisionId = s.EvidenceId
            LEFT JOIN dbo.SupervisorProductionEntryReview review ON review.EntryId = e.EntryId
            LEFT JOIN dbo.SupervisorProductionEntryRevisionReview revisionReview ON revisionReview.RevisionId = r.RevisionId
            WHERE ((@publication IS NOT NULL AND p.PublicationId = @publication)
                OR (@publication IS NULL AND p.MachineId = @machine AND p.ShiftScheduleAssignmentId = @assignment
                    AND p.ShiftId = @shift AND p.ShiftStartsAtUtc = @starts AND p.ShiftEndsAtUtc = @ends))
                AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedShiftProductionSource otherSource
                    WHERE otherSource.PublicationId = p.PublicationId AND otherSource.ReceiptId <> q.ReceiptId)
                AND p.Coverage = N'Complete'
                AND p.QuantityUnit = N'pieces' AND q.QuantityUnit = N'pieces'
                AND q.QualificationDecision = N'Qualified'
                AND q.MachineId = p.MachineId AND q.ShiftScheduleAssignmentId = p.ShiftScheduleAssignmentId
                AND q.ShiftId = p.ShiftId AND q.ShiftStartsAtUtc = p.ShiftStartsAtUtc
                AND q.ShiftEndsAtUtc = p.ShiftEndsAtUtc
                AND q.ProductionOrder = p.ProductionOrder AND q.PartNumber = p.PartNumber AND q.Operation = p.Operation
                AND q.EvidenceKind = CASE WHEN r.RevisionId IS NULL THEN N'SupervisorEntry' ELSE N'SupervisorRevision' END
                AND q.ProductionOrder = COALESCE(r.ProductionOrder, e.ProductionOrder)
                AND q.PartNumber = COALESCE(r.PartNumber, e.PartNumber)
                AND q.Operation = COALESCE(r.Operation, e.Operation)
                AND ((r.RevisionId IS NULL AND s.EvidenceId = e.EntryId AND review.DecisionId = s.DecisionId
                    AND review.Decision = N'Approved'
                    AND e.RecordedAtUtc <= review.ReviewedAtUtc AND review.ReviewedAtUtc <= h.RecordedAtUtc
                    AND e.GoodQuantity = s.GoodQuantity AND e.RejectedQuantity = s.RejectedQuantity)
                    OR (r.RevisionId IS NOT NULL AND revisionReview.DecisionId = s.DecisionId
                    AND revisionReview.Decision = N'Approved'
                    AND r.RevisedAtUtc <= revisionReview.ReviewedAtUtc AND revisionReview.ReviewedAtUtc <= h.RecordedAtUtc
                    AND r.GoodQuantity = s.GoodQuantity AND r.RejectedQuantity = s.RejectedQuantity))
                AND ((p.AuthorityReference = @supervisorAuthority AND q.AuthorityReference = @supervisorAuthority
                    AND p.PublicationId = q.ReceiptId AND p.PublicationId = h.CompletionRevisionId
                    AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedProductionVerification v WHERE v.ReceiptId = q.ReceiptId))
                    OR (p.AuthorityReference <> @supervisorAuthority
                    AND EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedProductionVerification v
                        WHERE v.ReceiptId = q.ReceiptId AND v.Coverage = N'Complete'
                            AND v.VerifiedProducedQuantity = q.ProducedQuantity
                            AND v.AuthorityReference = p.AuthorityReference AND q.AuthorityReference <> v.AuthorityReference
                            AND q.QualifiedAtUtc <= v.VerifiedAtUtc AND v.VerifiedAtUtc <= p.PublishedAtUtc)))
                AND p.AcceptedProducedQuantity = q.ProducedQuantity
                AND q.ProducedQuantity = s.GoodQuantity + s.RejectedQuantity
                AND h.IsCompleted = 1 AND h.ShiftEndsAtUtc <= h.RecordedAtUtc
                AND h.RecordedAtUtc <= q.QualifiedAtUtc
                AND q.QualifiedAtUtc <= p.PublishedAtUtc
                AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion newer
                    WHERE newer.MachineId = h.MachineId AND newer.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                    AND newer.ShiftId = h.ShiftId AND newer.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                    AND newer.ShiftEndsAtUtc = h.ShiftEndsAtUtc AND newer.RevisionNumber > h.RevisionNumber);
            """;

    private async Task<Evidence?> ReadCoreAsync(Guid? publicationId, ShiftScope? scope, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = CompletionSelect;
        command.Parameters.Add("@supervisorAuthority", SqlDbType.NVarChar, 200).Value = SqlServerSupervisorAuthoritativePublicationWriter.Authority;
        command.Parameters.Add("@publication", SqlDbType.UniqueIdentifier).Value = (object?)publicationId ?? DBNull.Value;
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = (object?)scope?.MachineId ?? DBNull.Value;
        command.Parameters.Add("@assignment", SqlDbType.NVarChar, 200).Value = (object?)scope?.AssignmentId ?? DBNull.Value;
        command.Parameters.Add("@shift", SqlDbType.NVarChar, 200).Value = (object?)scope?.ShiftId ?? DBNull.Value;
        command.Parameters.Add("@starts", SqlDbType.DateTimeOffset).Value = (object?)scope?.Starts ?? DBNull.Value;
        command.Parameters.Add("@ends", SqlDbType.DateTimeOffset).Value = (object?)scope?.Ends ?? DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var evidence = MaterializeEvidence(reader);
        return await reader.ReadAsync(cancellationToken) ? null : evidence;
    }

    private static Evidence? MaterializeEvidence(SqlDataReader reader)
    {
        var completion = reader.GetGuid(0);
        var quantity = reader.GetInt64(1);
        var sqlCycle = reader.GetSqlDecimal(2);
        decimal cycle;
        try { cycle = sqlCycle.Value; }
        catch (OverflowException) { return null; }
        var good = reader.GetInt64(3);
        var rejected = reader.GetInt64(4);
        var acceptedPublicationId = reader.GetGuid(5);
        if (reader.IsDBNull(6) || reader.IsDBNull(7) || reader.IsDBNull(8)) return null;
        var productionOrder = reader.GetString(6);
        var partNumber = reader.GetString(7);
        var operation = reader.GetString(8);
        if (quantity < 0 || cycle <= 0 || good < 0 || rejected < 0 || good > quantity || rejected != quantity - good) return null;
        // SQL decimal(38,12) and bigint can exceed the CLR decimal product range.
        if (quantity != 0 && cycle > decimal.MaxValue / quantity) return null;
        try
        {
            return new Evidence(acceptedPublicationId, completion, quantity, cycle, quantity * cycle, good, rejected)
            {
                ProductionOrder = productionOrder, PartNumber = partNumber, Operation = operation,
            };
        }
        catch (OverflowException) { return null; }
    }
}
