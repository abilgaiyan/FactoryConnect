using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record SupervisorReplacementPreparationRequest(
    Guid PreparationId, Guid OriginalPublicationId, Guid CandidateId, Guid? ExpectedPreviousPreparationId,
    MetricAggregationCheckpoint AggregationCut, MachineId MachineId, ShiftOccurrenceId Occurrence,
    Guid ReviewerUserId, string ReviewReason);

/// <summary>A reviewed, durable shadow transition. Not a reporting or effective quantity head.</summary>
public sealed record SupervisorReplacementPreparation(
    SupervisorReplacementPreparationRequest Request, int RevisionNumber,
    SupervisorReplacementQuantityPreview Preview, DateTimeOffset ReviewedAtUtc);

/// <summary>
/// Prepares exactly one independently reviewed replacement against a verified historical cut.
/// No processing cursor, accepted production, reference-time outcome or aggregate is written.
/// </summary>
public sealed class SqlServerSupervisorReplacementPreparationStore(string connectionString)
{
    public async Task<bool> PrepareAsync(SupervisorReplacementPreparationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.AggregationCut);
        ArgumentNullException.ThrowIfNull(request.Occurrence);
        if (request.PreparationId == Guid.Empty || request.OriginalPublicationId == Guid.Empty ||
            request.CandidateId == Guid.Empty || request.CandidateId == request.OriginalPublicationId ||
            request.ExpectedPreviousPreparationId == Guid.Empty ||
            request.ExpectedPreviousPreparationId == request.PreparationId || request.ReviewerUserId == Guid.Empty ||
            request.MachineId.IsEmpty || request.AggregationCut.StreamId.MachineId != request.MachineId ||
            request.Occurrence.SiteId.Value.Length > 256 || string.IsNullOrWhiteSpace(request.ReviewReason) ||
            request.ReviewReason.Length > 2000)
            throw new ArgumentException("Invalid replacement preparation request.", nameof(request));

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @lockResult int;
            EXEC @lockResult = sys.sp_getapplock @Resource = N'FactoryConnect.SupervisorPublicationPosition',
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @lockResult < 0 THROW 51150, 'Supervisor publication lineage unavailable.', 1;
            IF NOT EXISTS (SELECT 1 FROM dbo.LocalUser WHERE UserId = @reviewer AND IsActive = 1
                AND RoleName = N'Administrator')
                THROW 51155, 'Active administrator reviewer required.', 1;
            """;
        command.Parameters.Add("@reviewer", SqlDbType.UniqueIdentifier).Value = request.ReviewerUserId;
        await command.ExecuteNonQueryAsync(cancellationToken);

        // Identical retries remain idempotent even after either lineage advances.
        var existing = await ReadCoreAsync(connection, transaction, request.PreparationId, cancellationToken);
        if (existing is not null)
        {
            if (existing.Request != request)
                throw new InvalidOperationException("Conflicting replacement preparation retry.");
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        command.CommandText = """
            IF NOT EXISTS (SELECT 1 FROM dbo.SupervisorPublicationReplacement
                WHERE OriginalPublicationId = @root AND CandidateId = @candidate AND ActorUserId <> @reviewer)
                THROW 51156, 'Replacement requires a distinct reviewer and matching candidate.', 1;
            IF EXISTS (SELECT 1 FROM dbo.SupervisorReplacementPreparation WHERE CandidateId = @candidate)
                THROW 51157, 'Replacement candidate already prepared.', 1;
            DECLARE @head uniqueidentifier, @revision int = 0, @candidateRevision int = 0;
            SELECT TOP (1) @head = t.PreparationId, @revision = t.RevisionNumber, @candidateRevision = c.RevisionNumber
            FROM dbo.SupervisorReplacementPreparation t
            JOIN dbo.SupervisorPublicationReplacement c ON c.CandidateId = t.CandidateId
            WHERE t.OriginalPublicationId = @root ORDER BY t.RevisionNumber DESC;
            IF (@head IS NULL AND @expected IS NOT NULL)
                OR (@head IS NOT NULL AND (@expected IS NULL OR @head <> @expected))
                THROW 51158, 'Stale replacement preparation head.', 1;
            IF NOT EXISTS (SELECT 1 FROM dbo.SupervisorPublicationReplacement
                WHERE CandidateId = @candidate AND RevisionNumber > @candidateRevision)
                THROW 51158, 'Replacement preparation must advance candidate lineage.', 1;
            SELECT @revision + 1;
            """;
        command.Parameters.Add("@root", SqlDbType.UniqueIdentifier).Value = request.OriginalPublicationId;
        command.Parameters.Add("@candidate", SqlDbType.UniqueIdentifier).Value = request.CandidateId;
        command.Parameters.Add("@expected", SqlDbType.UniqueIdentifier).Value =
            (object?)request.ExpectedPreviousPreparationId ?? DBNull.Value;
        var revision = (int)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidDataException("Missing preparation revision."));

        // The historical proof is read-only and the original cut is immutable.
        // The exclusive lineage lock remains owned by this transaction through
        // proof, recheck and insert; no candidate head can advance in between.
        var frozen = await new SqlServerCompletedShiftIdealTimeReader(connectionString)
            .ReadAtAggregationCutAsync(request.AggregationCut, request.MachineId, request.Occurrence, cancellationToken)
            ?? throw new InvalidOperationException("Original canonical quantity proof unavailable.");
        var preview = await SqlServerSupervisorPublicationReplacementPreviewReader.ReadLockedAsync(
            connection, transaction, request.AggregationCut, request.MachineId, request.Occurrence,
            request.OriginalPublicationId, request.CandidateId, frozen, cancellationToken);

        command.CommandText = """
            INSERT dbo.SupervisorReplacementPreparation
                (PreparationId, OriginalPublicationId, CandidateId, PreviousPreparationId, RevisionNumber,
                 MetricAggregationProcessorRowId, AggregationPosition, SiteId, OriginalGood, OriginalRejected,
                 OriginalIdealCycleSeconds, ReplacementGood, ReplacementRejected, ReplacementIdealCycleSeconds,
                 ReviewerUserId, ReviewReason, ReviewedAtUtc)
            SELECT @id, @root, @candidate, @expected, @revision,
                p.MetricAggregationProcessorRowId, r.Position, @site, @og, @orr, @oc, @rg, @rr, @rc,
                @reviewer, @reason, TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00')
            FROM dbo.MetricAggregationProcessor p
            JOIN dbo.MetricInputStream s ON s.MetricInputStreamRowId = p.MetricInputStreamRowId
            JOIN dbo.MetricAggregationRevision r ON r.MetricAggregationProcessorRowId = p.MetricAggregationProcessorRowId
            WHERE p.ProcessorKeyBinary = @processor AND s.MachineId = @machine AND s.StreamKeyBinary = @stream
                AND r.Position = @position;
            IF @@ROWCOUNT <> 1 THROW 51159, 'Exact original aggregation revision unavailable.', 1;
            """;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = request.PreparationId;
        command.Parameters.Add("@revision", SqlDbType.Int).Value = revision;
        command.Parameters.Add("@processor", SqlDbType.VarBinary, 512).Value =
            OrdinalStringKeyCodec.Encode(request.AggregationCut.ProcessorId.Value);
        command.Parameters.Add("@stream", SqlDbType.VarBinary, 512).Value =
            OrdinalStringKeyCodec.Encode(request.AggregationCut.StreamId.StreamKey);
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = request.MachineId.Value;
        var position = command.Parameters.Add("@position", SqlDbType.Decimal);
        position.Precision = 20;
        position.Scale = 0;
        position.Value = (decimal)request.AggregationCut.Position.Value;
        command.Parameters.Add("@site", SqlDbType.NVarChar, 256).Value = request.Occurrence.SiteId.Value;
        command.Parameters.Add("@og", SqlDbType.BigInt).Value = preview.OriginalGood;
        command.Parameters.Add("@orr", SqlDbType.BigInt).Value = preview.OriginalRejected;
        AddCycle(command, "@oc", preview.OriginalIdealCycleSeconds);
        command.Parameters.Add("@rg", SqlDbType.BigInt).Value = preview.ReplacementGood;
        command.Parameters.Add("@rr", SqlDbType.BigInt).Value = preview.ReplacementRejected;
        AddCycle(command, "@rc", preview.ReplacementIdealCycleSeconds);
        command.Parameters.Add("@reason", SqlDbType.NVarChar, 2000).Value = request.ReviewReason;
        await command.ExecuteNonQueryAsync(cancellationToken);
        // Validate the entire retained prefix and read back the exact inserted
        // receipt before commit; a corrupt predecessor cannot acquire a successor.
        var persisted = await ReadCoreAsync(connection, transaction, request.PreparationId, cancellationToken);
        if (persisted is null || persisted.Request != request || persisted.Preview != preview || persisted.RevisionNumber != revision)
            throw new InvalidDataException("Replacement preparation readback did not match the reviewed request.");
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public Task<SupervisorReplacementPreparation?> ReadAsync(Guid preparationId,
        CancellationToken cancellationToken = default) =>
        ReadWithLineageLockAsync(preparationId, false, cancellationToken);

    /// <summary>Point-in-time current-head qualification, not activation authority.
    /// Historical reads remain available after supersession or actor deactivation.</summary>
    public Task<SupervisorReplacementPreparation?> ReadCurrentAsync(Guid preparationId,
        CancellationToken cancellationToken = default) =>
        ReadWithLineageLockAsync(preparationId, true, cancellationToken);

    private async Task<SupervisorReplacementPreparation?> ReadWithLineageLockAsync(Guid preparationId,
        bool requireCurrent, CancellationToken cancellationToken)
    {
        if (preparationId == Guid.Empty)
            throw new ArgumentException("Preparation identity required.", nameof(preparationId));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                DECLARE @lockResult int;
                EXEC @lockResult = sys.sp_getapplock @Resource = N'FactoryConnect.SupervisorPublicationPosition',
                    @LockMode = 'Shared', @LockOwner = 'Transaction', @LockTimeout = 10000;
                IF @lockResult < 0 THROW 51150, 'Supervisor publication lineage unavailable.', 1;
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        var result = await ReadCoreAsync(connection, transaction, preparationId, cancellationToken, requireCurrent);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private static async Task<SupervisorReplacementPreparation?> ReadCoreAsync(SqlConnection connection,
        SqlTransaction transaction, Guid id, CancellationToken cancellationToken, bool requireCurrent = false)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT t.PreparationId, t.OriginalPublicationId, t.CandidateId, t.PreviousPreparationId,
                t.RevisionNumber, p.ProcessorKey, s.StreamKey, t.AggregationPosition, s.MachineId,
                t.SiteId, o.ShiftScheduleAssignmentId, o.ShiftId, o.ShiftStartsAtUtc, o.ShiftEndsAtUtc,
                c.RevisionNumber, t.OriginalGood, t.OriginalRejected, t.OriginalIdealCycleSeconds,
                t.ReplacementGood, t.ReplacementRejected, t.ReplacementIdealCycleSeconds,
                t.ReviewerUserId, t.ReviewReason, t.ReviewedAtUtc,
                CAST(CASE WHEN EXISTS (
                    SELECT 1 FROM dbo.SupervisorPublicationReplacement x
                    LEFT JOIN dbo.SupervisorPublicationReplacement prev
                        ON prev.OriginalPublicationId = x.OriginalPublicationId
                        AND prev.CandidateId = x.PreviousCandidateId
                    WHERE x.OriginalPublicationId = t.OriginalPublicationId AND x.RevisionNumber <= c.RevisionNumber
                    AND ((x.RevisionNumber = 1 AND x.PreviousCandidateId IS NOT NULL)
                        OR (x.RevisionNumber > 1 AND (prev.CandidateId IS NULL
                            OR prev.RevisionNumber <> x.RevisionNumber - 1)))
                ) OR EXISTS (
                    SELECT 1 FROM dbo.SupervisorReplacementPreparation x
                    JOIN dbo.SupervisorPublicationReplacement xc ON xc.CandidateId = x.CandidateId
                        AND xc.OriginalPublicationId = x.OriginalPublicationId
                    LEFT JOIN dbo.SupervisorReplacementPreparation prev
                        ON prev.OriginalPublicationId = x.OriginalPublicationId
                        AND prev.PreparationId = x.PreviousPreparationId
                    LEFT JOIN dbo.SupervisorPublicationReplacement pc ON pc.CandidateId = prev.CandidateId
                    WHERE x.OriginalPublicationId = t.OriginalPublicationId AND x.RevisionNumber <= t.RevisionNumber
                    AND (x.OriginalGood <> t.OriginalGood OR x.OriginalRejected <> t.OriginalRejected
                        OR x.OriginalIdealCycleSeconds <> t.OriginalIdealCycleSeconds
                        OR x.ReplacementGood <> xc.GoodQuantity OR x.ReplacementRejected <> xc.RejectedQuantity
                        OR x.ReplacementIdealCycleSeconds <> xc.IdealCycleSeconds OR x.ReviewerUserId = xc.ActorUserId
                        OR (x.RevisionNumber = 1 AND x.PreviousPreparationId IS NOT NULL)
                        OR (x.RevisionNumber > 1 AND (prev.PreparationId IS NULL
                            OR prev.RevisionNumber <> x.RevisionNumber - 1
                            OR pc.RevisionNumber >= xc.RevisionNumber)))
                ) THEN 0 ELSE 1 END AS bit),
                CAST(CASE WHEN NOT EXISTS (
                    SELECT 1 FROM dbo.SupervisorPublicationReplacement newer
                    WHERE newer.OriginalPublicationId = t.OriginalPublicationId AND newer.RevisionNumber > c.RevisionNumber
                ) AND NOT EXISTS (
                    SELECT 1 FROM dbo.SupervisorReplacementPreparation newer
                    WHERE newer.OriginalPublicationId = t.OriginalPublicationId AND newer.RevisionNumber > t.RevisionNumber
                ) AND EXISTS (
                    SELECT 1 FROM dbo.LocalUser actor
                    WHERE actor.UserId = c.ActorUserId AND actor.IsActive = 1 AND actor.RoleName = N'Administrator'
                ) AND EXISTS (
                    SELECT 1 FROM dbo.LocalUser reviewer
                    WHERE reviewer.UserId = t.ReviewerUserId AND reviewer.IsActive = 1 AND reviewer.RoleName = N'Administrator'
                ) THEN 1 ELSE 0 END AS bit)
            FROM dbo.SupervisorReplacementPreparation t
            JOIN dbo.SupervisorPublicationReplacement c ON c.CandidateId = t.CandidateId
                AND c.OriginalPublicationId = t.OriginalPublicationId
            JOIN dbo.SupervisorAcceptedShiftProduction o ON o.PublicationId = t.OriginalPublicationId
            JOIN dbo.MetricAggregationProcessor p ON p.MetricAggregationProcessorRowId = t.MetricAggregationProcessorRowId
            JOIN dbo.MetricInputStream s ON s.MetricInputStreamRowId = p.MetricInputStreamRowId AND s.MachineId = o.MachineId
            WHERE t.PreparationId = @id;
            """;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var machine = new MachineId(reader.GetGuid(8));
        var checkpoint = new MetricAggregationCheckpoint(new MetricAggregationProcessorId(reader.GetString(5)),
            new MetricInputStreamId(machine, reader.GetString(6)),
            new MetricInputPosition(checked((ulong)reader.GetDecimal(7))));
        var occurrence = new ShiftOccurrenceId(new SiteId(reader.GetString(9)),
            new ShiftScheduleAssignmentId(reader.GetString(10)), new ShiftId(reader.GetString(11)),
            reader.GetDateTimeOffset(12), reader.GetDateTimeOffset(13));
        var request = new SupervisorReplacementPreparationRequest(reader.GetGuid(0), reader.GetGuid(1),
            reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetGuid(3), checkpoint, machine, occurrence,
            reader.GetGuid(21), reader.GetString(22));
        var preview = new SupervisorReplacementQuantityPreview(checkpoint, machine, occurrence,
            request.OriginalPublicationId, request.CandidateId, reader.GetInt32(14),
            checked((int)reader.GetInt64(15)), checked((int)reader.GetInt64(16)), reader.GetDecimal(17),
            checked((int)reader.GetInt64(18)), checked((int)reader.GetInt64(19)), reader.GetDecimal(20));
        if (!reader.GetBoolean(24))
            throw new InvalidDataException("Replacement preparation lineage or operand evidence is inconsistent.");
        if (requireCurrent && !reader.GetBoolean(25))
            throw new InvalidOperationException("Replacement preparation is stale or current administrator authority is unavailable.");
        var result = new SupervisorReplacementPreparation(request, reader.GetInt32(4), preview, reader.GetDateTimeOffset(23));
        await reader.DisposeAsync();

        // Rebind the durable snapshot to the original qualified publication,
        // not just the same root identifier or total produced quantity.
        var original = (await SqlServerSupervisorPublicationSourceReader.ReadCoreAsync(connection, transaction,
            machine, 0, 1, request.OriginalPublicationId, cancellationToken)).SingleOrDefault();
        if (original is null || original.GoodQuantity != preview.OriginalGood ||
            original.RejectedQuantity != preview.OriginalRejected || original.IdealCycleSeconds != preview.OriginalIdealCycleSeconds)
            throw new InvalidDataException("Replacement preparation original operands disagree with the qualified publication.");
        return result;
    }

    private static void AddCycle(SqlCommand command, string name, decimal value)
    {
        var parameter = command.Parameters.Add(name, SqlDbType.Decimal);
        parameter.Precision = 38;
        parameter.Scale = 12;
        parameter.Value = value;
    }
}
