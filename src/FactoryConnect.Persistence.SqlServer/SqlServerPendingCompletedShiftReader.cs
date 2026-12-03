using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Bounded discovery only. A candidate is not proof of population coverage.
public sealed class SqlServerPendingCompletedShiftReader(string connectionString)
{
    public sealed record Candidate(Guid CompletionRevisionId, Guid MachineId, string AssignmentId,
        string ShiftId, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, DateTimeOffset RecordedAtUtc);
    public sealed record Page(IReadOnlyList<Candidate> Items, bool HasMore);

    public async Task<Page> ReadAsync(DateTimeOffset recordedFromUtc, DateTimeOffset recordedBeforeUtc,
        int pageSize, DateTimeOffset? afterRecordedAtUtc = null, Guid? afterCompletionId = null,
        CancellationToken cancellationToken = default)
    {
        if (recordedFromUtc.Offset != TimeSpan.Zero || recordedBeforeUtc.Offset != TimeSpan.Zero ||
            recordedBeforeUtc <= recordedFromUtc || recordedBeforeUtc - recordedFromUtc > TimeSpan.FromDays(31) ||
            pageSize is < 1 or > 200 || afterRecordedAtUtc.HasValue != afterCompletionId.HasValue ||
            (afterRecordedAtUtc.HasValue && (afterRecordedAtUtc.Value.Offset != TimeSpan.Zero ||
                afterRecordedAtUtc.Value < recordedFromUtc || afterRecordedAtUtc.Value >= recordedBeforeUtc)) ||
            afterCompletionId == Guid.Empty)
            throw new ArgumentException("Invalid completed shift discovery window or cursor.");

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (@limit) h.CompletionRevisionId, h.MachineId, h.ShiftScheduleAssignmentId,
                h.ShiftId, h.ShiftStartsAtUtc, h.ShiftEndsAtUtc, h.RecordedAtUtc
            FROM dbo.SupervisorShiftCompletion h
            JOIN dbo.SupervisorCompletionEvidence s ON s.CompletionRevisionId = h.CompletionRevisionId
            WHERE h.IsCompleted = 1 AND h.RecordedAtUtc >= @from AND h.RecordedAtUtc < @before
              AND (@after IS NULL OR h.RecordedAtUtc > @after
                   OR (h.RecordedAtUtc = @after AND h.CompletionRevisionId > @afterId))
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion newer
                  WHERE newer.MachineId = h.MachineId AND newer.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                    AND newer.ShiftId = h.ShiftId AND newer.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                    AND newer.ShiftEndsAtUtc = h.ShiftEndsAtUtc AND newer.RevisionNumber > h.RevisionNumber)
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedShiftProduction p
                  WHERE p.MachineId = h.MachineId AND p.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                    AND p.ShiftId = h.ShiftId AND p.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                    AND p.ShiftEndsAtUtc = h.ShiftEndsAtUtc)
            ORDER BY h.RecordedAtUtc, h.CompletionRevisionId;
            """;
        command.Parameters.Add("@limit", SqlDbType.Int).Value = pageSize + 1;
        command.Parameters.Add("@from", SqlDbType.DateTimeOffset).Value = recordedFromUtc;
        command.Parameters.Add("@before", SqlDbType.DateTimeOffset).Value = recordedBeforeUtc;
        command.Parameters.Add("@after", SqlDbType.DateTimeOffset).Value = (object?)afterRecordedAtUtc ?? DBNull.Value;
        command.Parameters.Add("@afterId", SqlDbType.UniqueIdentifier).Value = (object?)afterCompletionId ?? DBNull.Value;
        var items = new List<Candidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            items.Add(new Candidate(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                reader.GetString(3), reader.GetDateTimeOffset(4), reader.GetDateTimeOffset(5), reader.GetDateTimeOffset(6)));
        return new Page(items.Take(pageSize).ToArray(), items.Count > pageSize);
    }
}
