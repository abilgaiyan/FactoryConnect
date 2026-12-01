using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record SupervisorShiftReviewReadiness(long DeclarationCount, long PendingCurrentReviews, long RejectedCurrentReviews, long ApprovedCurrentReviews);

public sealed class SqlServerSupervisorShiftReviewReadinessReader(string connectionString)
{
    public async Task<SupervisorShiftReviewReadiness> ReadAsync(Guid machineId, string assignmentId,
        string shiftId, DateTimeOffset starts, DateTimeOffset ends, CancellationToken cancellationToken)
    {
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 ||
            starts.Offset != TimeSpan.Zero || ends.Offset != TimeSpan.Zero || ends <= starts ||
            ends - starts > TimeSpan.FromDays(1))
            throw new ArgumentException("Exact UTC shift scope required.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT_BIG(*),
                COUNT_BIG(CASE WHEN d.Decision IS NULL THEN 1 END),
                COUNT_BIG(CASE WHEN d.Decision = 'Rejected' THEN 1 END),
                COUNT_BIG(CASE WHEN d.Decision = 'Approved' THEN 1 END)
            FROM dbo.SupervisorProductionEntry e
            OUTER APPLY (SELECT TOP (1) RevisionId FROM dbo.SupervisorProductionEntryRevision
                WHERE EntryId = e.EntryId ORDER BY RevisionNumber DESC) r
            LEFT JOIN dbo.SupervisorProductionEntryReview v ON v.EntryId = e.EntryId
            LEFT JOIN dbo.SupervisorProductionEntryRevisionReview rv ON rv.RevisionId = r.RevisionId
            CROSS APPLY (SELECT CASE WHEN r.RevisionId IS NULL THEN v.Decision ELSE rv.Decision END AS Decision) d
            WHERE e.MachineId = @machine AND e.ShiftScheduleAssignmentId = @assignment
                AND e.ShiftId = @shift AND e.ShiftStartsAtUtc = @starts AND e.ShiftEndsAtUtc = @ends;
            """;
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId;
        command.Parameters.Add("@assignment", SqlDbType.NVarChar, 200).Value = assignmentId;
        command.Parameters.Add("@shift", SqlDbType.NVarChar, 200).Value = shiftId;
        command.Parameters.Add("@starts", SqlDbType.DateTimeOffset).Value = starts;
        command.Parameters.Add("@ends", SqlDbType.DateTimeOffset).Value = ends;
        SupervisorShiftReviewReadiness result;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Missing review summary.");
            result = new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3));
        }
        if (result.DeclarationCount != result.PendingCurrentReviews + result.RejectedCurrentReviews + result.ApprovedCurrentReviews)
            throw new InvalidOperationException("Unknown current review state.");
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
