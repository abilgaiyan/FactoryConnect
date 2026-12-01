using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record SupervisorApprovedDemoEvidence(Guid EntryId, Guid EvidenceId, Guid DecisionId,
    string ProductionOrder, string PartNumber, string Operation, long GoodQuantity, long RejectedQuantity, decimal? IdealCycleSeconds = null, string? CycleSource = null)

{
    public long ProducedQuantity => checked(GoodQuantity + RejectedQuantity);
    public decimal? IdealProductionSeconds => IdealCycleSeconds * ProducedQuantity;
    public decimal? QualityRatio => ProducedQuantity == 0 ? null : (decimal)GoodQuantity / ProducedQuantity;
}

// Demo-only evidence. Never publishes independent verification or canonical metric facts.
public sealed class SqlServerSupervisorApprovedDemoEvidenceReader(string connectionString)
{
    public async Task<SupervisorApprovedDemoEvidence?> ReadAsync(Guid machineId, string assignmentId,
        string shiftId, DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 ||
            startsAtUtc.Offset != TimeSpan.Zero || endsAtUtc.Offset != TimeSpan.Zero ||
            endsAtUtc <= startsAtUtc || endsAtUtc - startsAtUtc > TimeSpan.FromDays(1))
            throw new ArgumentException("Exact UTC shift scope required.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        var result = await ReadCoreAsync(connection, transaction, machineId, assignmentId, shiftId, startsAtUtc, endsAtUtc, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    internal static async Task<SupervisorApprovedDemoEvidence?> ReadCoreAsync(SqlConnection connection,
        SqlTransaction transaction, Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT TOP (2) e.EntryId, COALESCE(r.RevisionId, e.EntryId),
                CASE WHEN r.RevisionId IS NULL THEN v.DecisionId ELSE rv.DecisionId END,
                COALESCE(r.ProductionOrder, e.ProductionOrder),
                COALESCE(r.PartNumber, e.PartNumber), COALESCE(r.Operation, e.Operation),
                CASE WHEN r.RevisionId IS NULL THEN e.GoodQuantity ELSE r.GoodQuantity END,
                CASE WHEN r.RevisionId IS NULL THEN e.RejectedQuantity ELSE r.RejectedQuantity END,
                CASE WHEN r.RevisionId IS NULL THEN v.Decision ELSE rv.Decision END,
                CASE WHEN r.RevisionId IS NULL THEN v.ReviewedAtUtc ELSE rv.ReviewedAtUtc END,
                COALESCE(r.RevisedAtUtc, e.RecordedAtUtc)
            FROM dbo.SupervisorProductionEntry e
            OUTER APPLY (SELECT TOP (1) * FROM dbo.SupervisorProductionEntryRevision
                WHERE EntryId = e.EntryId ORDER BY RevisionNumber DESC) r
            LEFT JOIN dbo.SupervisorProductionEntryReview v ON v.EntryId = e.EntryId
            LEFT JOIN dbo.SupervisorProductionEntryRevisionReview rv ON rv.RevisionId = r.RevisionId
            WHERE e.MachineId = @machine AND e.ShiftScheduleAssignmentId = @assignment
                AND e.ShiftId = @shift AND e.ShiftStartsAtUtc = @starts AND e.ShiftEndsAtUtc = @ends
                AND e.ShiftEndsAtUtc <= TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00');
            """;
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId;
        command.Parameters.Add("@assignment", SqlDbType.NVarChar, 200).Value = assignmentId;
        command.Parameters.Add("@shift", SqlDbType.NVarChar, 200).Value = shiftId;
        command.Parameters.Add("@starts", SqlDbType.DateTimeOffset).Value = startsAtUtc;
        command.Parameters.Add("@ends", SqlDbType.DateTimeOffset).Value = endsAtUtc;
        SupervisorApprovedDemoEvidence? result = null;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken) &&
                !reader.IsDBNull(2) && !reader.IsDBNull(6) && !reader.IsDBNull(7) &&
                !reader.IsDBNull(8) && reader.GetString(8) == "Approved" &&
                !reader.IsDBNull(9) && reader.GetDateTimeOffset(9) >= reader.GetDateTimeOffset(10) &&
                reader.GetDateTimeOffset(9) <= DateTimeOffset.UtcNow)
            {
                var good = reader.GetInt64(6);
                var rejected = reader.GetInt64(7);
                if (good >= 0 && rejected >= 0 && good <= long.MaxValue - rejected)
                    result = new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                        reader.GetString(3), reader.GetString(4), reader.GetString(5), good, rejected);
                if (await reader.ReadAsync(cancellationToken))
                    result = null;
            }
        }
        if (result is not null)
        {
            var cut = DateTimeOffset.UtcNow;
            var context = new SupervisorCycleContext(machineId, assignmentId, shiftId, startsAtUtc, endsAtUtc,
                result.ProductionOrder, result.PartNumber, result.Operation);
            SqlServerSupervisorCycleDefaultStore.Validate(context);
            var cycles = await SqlServerSupervisorShiftIdealCycleStore.ListCoreAsync(connection, transaction,
                machineId, assignmentId, startsAtUtc, endsAtUtc, cancellationToken);
            var reviews = await SqlServerSupervisorCycleReviewStore.ListCoreAsync(connection, transaction,
                machineId, assignmentId, shiftId, startsAtUtc, endsAtUtc, cut, cancellationToken);
            var snapshot = await SqlServerSupervisorCycleDefaultStore.ReadCoreAsync(connection, transaction,
                context, cancellationToken);
            var cycleContext = new SupervisorShiftIdealCycleRevision(Guid.Empty, machineId, assignmentId,
                shiftId, startsAtUtc, endsAtUtc, 0, 0m, result.ProductionOrder, result.PartNumber,
                result.Operation, null, "", cut);
            var effective = SupervisorEffectiveCycleSelection.Select(cycleContext, cycles, reviews, snapshot, cut);
            result = result with { IdealCycleSeconds = effective.Seconds, CycleSource = effective.Source };
        }
        return result;
    }
}
