using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>
/// Shadow operands only. No metric input positions, production admission,
/// effective-head transition or reporting authority are conferred by this result.
/// </summary>
public sealed record SupervisorReplacementQuantityPreview(
    MetricAggregationCheckpoint OriginalAggregationCut, MachineId MachineId,
    ShiftOccurrenceId Occurrence, Guid OriginalPublicationId, Guid CandidateId,
    int CandidateRevision, int OriginalGood, int OriginalRejected, decimal OriginalIdealCycleSeconds,
    int ReplacementGood, int ReplacementRejected, decimal ReplacementIdealCycleSeconds)
{
    public int OriginalProduced => checked(OriginalGood + OriginalRejected);
    public int ReplacementProduced => checked(ReplacementGood + ReplacementRejected);
    public decimal OriginalIdealProductionSeconds => checked(OriginalProduced * OriginalIdealCycleSeconds);
    public decimal ReplacementIdealProductionSeconds =>
        SupervisorPublicationReplacementCandidate.RequireReferenceTimeRepresentable(ReplacementProduced, ReplacementIdealCycleSeconds);
}

/// <summary>
/// COR-03 shadow quantity proof. Binds a durable current candidate to the sole
/// matching canonical original source at an exact immutable aggregation cut.
/// Does not publish or modify any evidence.
/// </summary>
public sealed class SqlServerSupervisorPublicationReplacementPreviewReader(string connectionString)
{
    public async Task<SupervisorReplacementQuantityPreview> ReadAsync(
        MetricAggregationCheckpoint checkpoint, MachineId machineId, ShiftOccurrenceId occurrence,
        Guid originalPublicationId, Guid expectedCandidateId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(occurrence);
        if (machineId.IsEmpty || checkpoint.StreamId.MachineId != machineId ||
            originalPublicationId == Guid.Empty || expectedCandidateId == Guid.Empty ||
            originalPublicationId == expectedCandidateId)
            throw new ArgumentException("Invalid replacement preview identity.");

        // This existing proof checks the real approved frozen operands and the sole
        // historical quantity source, including the full scope and source identity.
        var frozen = await new SqlServerCompletedShiftIdealTimeReader(connectionString)
            .ReadAtAggregationCutAsync(checkpoint, machineId, occurrence, cancellationToken);
        if (frozen is null || frozen.PublicationId != originalPublicationId)
            throw new InvalidOperationException("Original publication is not the sole matching quantity source at this cut.");

        // The original cut is immutable. Serialize candidate-head inspection with
        // the COR-02 append boundary, and verify the same original again under it.
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @lockResult int;
            EXEC @lockResult = sys.sp_getapplock @Resource = N'FactoryConnect.SupervisorPublicationPosition',
                @LockMode = 'Shared', @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @lockResult < 0 THROW 51150, 'Supervisor publication lineage unavailable.', 1;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);

        var preview = await ReadLockedAsync(connection, transaction, checkpoint, machineId, occurrence,
            originalPublicationId, expectedCandidateId, frozen, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return preview;
    }

    internal static async Task<SupervisorReplacementQuantityPreview> ReadLockedAsync(
        SqlConnection connection, SqlTransaction transaction, MetricAggregationCheckpoint checkpoint,
        MachineId machineId, ShiftOccurrenceId occurrence, Guid originalPublicationId, Guid expectedCandidateId,
        SqlServerCompletedShiftIdealTimeReader.Evidence frozen, CancellationToken cancellationToken)
    {
        if (frozen.PublicationId != originalPublicationId)
            throw new InvalidOperationException("Original publication does not match the cut proof.");
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var root = (await SqlServerSupervisorPublicationSourceReader.ReadCoreAsync(connection, transaction,
            machineId, 0, 1, originalPublicationId, cancellationToken)).SingleOrDefault();
        if (root is null || root.AssignmentId != occurrence.ShiftScheduleAssignmentId.Value ||
            root.ShiftId != occurrence.ShiftId.Value || root.StartsAtUtc != occurrence.StartsAtUtc ||
            root.EndsAtUtc != occurrence.EndsAtUtc || root.GoodQuantity != frozen.GoodQuantity ||
            root.RejectedQuantity != frozen.RejectedQuantity || root.IdealCycleSeconds != frozen.IdealCycleSeconds ||
            root.ProductionOrder != frozen.ProductionOrder || root.PartNumber != frozen.PartNumber ||
            root.Operation != frozen.Operation)
            throw new InvalidOperationException("Original supervisor publication changed during preview.");

        command.CommandText = """
            SELECT TOP (1) CandidateId, RevisionNumber, GoodQuantity, RejectedQuantity, IdealCycleSeconds
            FROM dbo.SupervisorPublicationReplacement
            WHERE OriginalPublicationId = @root ORDER BY RevisionNumber DESC;
            """;
        command.Parameters.Add("@root", SqlDbType.UniqueIdentifier).Value = originalPublicationId;
        SupervisorReplacementQuantityPreview preview;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken) || reader.GetGuid(0) != expectedCandidateId)
                throw new InvalidOperationException("Expected replacement candidate is not the current lineage head.");

            preview = new SupervisorReplacementQuantityPreview(checkpoint, machineId, occurrence,
                originalPublicationId, expectedCandidateId, reader.GetInt32(1), root.GoodQuantity,
                root.RejectedQuantity, root.IdealCycleSeconds, checked((int)reader.GetInt64(2)),
                checked((int)reader.GetInt64(3)), reader.GetDecimal(4));
        }

        // Force validation of the full prospective quantity/reference-time operands.
        // A zero replacement is legitimate; negative and unrepresentable values fail closed.
        if (preview.CandidateRevision < 1 || preview.ReplacementGood < 0 || preview.ReplacementRejected < 0 ||
            preview.ReplacementIdealCycleSeconds <= 0)
            throw new InvalidOperationException("Invalid shadow replacement operands.");
        _ = preview.ReplacementIdealProductionSeconds;
        return preview;
    }
}
