using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record SupervisorShiftCompletionRevision(Guid CompletionRevisionId, Guid MachineId,
    string ShiftScheduleAssignmentId, string ShiftId, DateTimeOffset ShiftStartsAtUtc,
    DateTimeOffset ShiftEndsAtUtc, int RevisionNumber, bool IsCompleted, string RecordedBy, string? Reason);

public sealed class SqlServerSupervisorShiftCompletionStore(string connectionString)
{
    public sealed record HistoryItem(Guid CompletionRevisionId, int RevisionNumber, bool IsCompleted,
        string RecordedBy, DateTimeOffset RecordedAtUtc, string? Reason);
    public sealed record HistoryPage(HistoryItem? Current, IReadOnlyList<HistoryItem> Items, bool HasMore);

    public async Task<HistoryPage> ReadAsync(Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset starts, DateTimeOffset ends, int? beforeRevision, CancellationToken cancellationToken)
    {
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 || starts.Offset != TimeSpan.Zero ||
            ends.Offset != TimeSpan.Zero || ends <= starts || ends - starts > TimeSpan.FromDays(1) ||
            beforeRevision is <= 0)
            throw new ArgumentException("Invalid completion history scope.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = machineId;
        command.Parameters.Add("@Assignment", SqlDbType.NVarChar, 200).Value = assignmentId;
        command.Parameters.Add("@Shift", SqlDbType.NVarChar, 200).Value = shiftId;
        command.Parameters.Add("@Starts", SqlDbType.DateTimeOffset).Value = starts;
        command.Parameters.Add("@Ends", SqlDbType.DateTimeOffset).Value = ends;
        command.Parameters.Add("@Before", SqlDbType.Int).Value = (object?)beforeRevision ?? DBNull.Value;
        command.CommandText = """
            SELECT TOP (1) CompletionRevisionId, RevisionNumber, IsCompleted, RecordedBy, RecordedAtUtc, Reason
            FROM dbo.SupervisorShiftCompletion
            WHERE MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment AND ShiftId = @Shift
                AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends ORDER BY RevisionNumber DESC;
            SELECT TOP (26) CompletionRevisionId, RevisionNumber, IsCompleted, RecordedBy, RecordedAtUtc, Reason
            FROM dbo.SupervisorShiftCompletion
            WHERE MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment AND ShiftId = @Shift
                AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends
                AND (@Before IS NULL OR RevisionNumber < @Before) ORDER BY RevisionNumber DESC;
            """;
        static HistoryItem ReadItem(SqlDataReader reader) => new(reader.GetGuid(0), reader.GetInt32(1),
            reader.GetBoolean(2), reader.GetString(3), reader.GetDateTimeOffset(4),
            reader.IsDBNull(5) ? null : reader.GetString(5));
        HistoryItem? current;
        var items = new List<HistoryItem>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            current = await reader.ReadAsync(cancellationToken) ? ReadItem(reader) : null;
            if (!await reader.NextResultAsync(cancellationToken))
                throw new InvalidOperationException("Missing completion history result.");
            while (await reader.ReadAsync(cancellationToken))
                items.Add(ReadItem(reader));
        }
        await transaction.CommitAsync(cancellationToken);
        return new(current, items.Take(25).ToArray(), items.Count > 25);
    }

    public sealed record CompletedEvidence(Guid CompletionRevisionId, Guid EntryId, Guid EvidenceId,
        Guid DecisionId, long GoodQuantity, long RejectedQuantity, decimal IdealCycleSeconds);

    // Read only the current completed occurrence. A reopened or legacy unsnapshotted
    // occurrence is not eligible for automatic processing.
    public async Task<CompletedEvidence?> ReadCompletedEvidenceAsync(Guid machineId, string assignmentId,
        string shiftId, DateTimeOffset starts, DateTimeOffset ends, CancellationToken cancellationToken = default)
    {
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 || starts.Offset != TimeSpan.Zero ||
            ends.Offset != TimeSpan.Zero || ends <= starts || ends - starts > TimeSpan.FromDays(1))
            throw new ArgumentException("Invalid completion evidence scope.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = machineId;
        command.Parameters.Add("@Assignment", SqlDbType.NVarChar, 200).Value = assignmentId;
        command.Parameters.Add("@Shift", SqlDbType.NVarChar, 200).Value = shiftId;
        command.Parameters.Add("@Starts", SqlDbType.DateTimeOffset).Value = starts;
        command.Parameters.Add("@Ends", SqlDbType.DateTimeOffset).Value = ends;
        command.CommandText = """
            SELECT h.CompletionRevisionId, e.EntryId, e.EvidenceId, e.DecisionId,
                e.GoodQuantity, e.RejectedQuantity, e.IdealCycleSeconds
            FROM (
                SELECT TOP (1) CompletionRevisionId, IsCompleted
                FROM dbo.SupervisorShiftCompletion
                WHERE MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment
                    AND ShiftId = @Shift AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends
                ORDER BY RevisionNumber DESC
            ) h
            JOIN dbo.SupervisorCompletionEvidence e ON e.CompletionRevisionId = h.CompletionRevisionId
            WHERE h.IsCompleted = 1;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new CompletedEvidence(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.GetGuid(3), reader.GetInt64(4), reader.GetInt64(5), reader.GetDecimal(6))
            : null;
    }

    public async Task<bool> AppendAsync(SupervisorShiftCompletionRevision revision,
        Guid? expectedHeadRevisionId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(revision);
        if (revision.CompletionRevisionId == Guid.Empty || revision.MachineId == Guid.Empty ||
            revision.RevisionNumber < 1 || revision.IsCompleted != (revision.RevisionNumber % 2 == 1) ||
            string.IsNullOrWhiteSpace(revision.ShiftScheduleAssignmentId) || revision.ShiftScheduleAssignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(revision.ShiftId) || revision.ShiftId.Length > 200 ||
            string.IsNullOrWhiteSpace(revision.RecordedBy) || revision.RecordedBy.Length > 200 ||
            revision.Reason?.Length > 2000 || (!revision.IsCompleted && string.IsNullOrWhiteSpace(revision.Reason)) ||
            revision.ShiftStartsAtUtc.Offset != TimeSpan.Zero || revision.ShiftEndsAtUtc.Offset != TimeSpan.Zero ||
            revision.ShiftEndsAtUtc <= revision.ShiftStartsAtUtc ||
            revision.ShiftEndsAtUtc - revision.ShiftStartsAtUtc > TimeSpan.FromDays(1))
            throw new ArgumentException("Invalid completion revision.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = revision.CompletionRevisionId;
        command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = revision.MachineId;
        command.Parameters.Add("@Assignment", SqlDbType.NVarChar, 200).Value = revision.ShiftScheduleAssignmentId;
        command.Parameters.Add("@Shift", SqlDbType.NVarChar, 200).Value = revision.ShiftId;
        command.Parameters.Add("@Starts", SqlDbType.DateTimeOffset).Value = revision.ShiftStartsAtUtc;
        command.Parameters.Add("@Ends", SqlDbType.DateTimeOffset).Value = revision.ShiftEndsAtUtc;
        command.Parameters.Add("@Number", SqlDbType.Int).Value = revision.RevisionNumber;
        command.Parameters.Add("@Completed", SqlDbType.Bit).Value = revision.IsCompleted;
        command.Parameters.Add("@Actor", SqlDbType.NVarChar, 200).Value = revision.RecordedBy;
        command.Parameters.Add("@Reason", SqlDbType.NVarChar, 2000).Value = (object?)revision.Reason ?? DBNull.Value;
        command.Parameters.Add("@Expected", SqlDbType.UniqueIdentifier).Value = (object?)expectedHeadRevisionId ?? DBNull.Value;
        command.CommandText = """
            IF NOT EXISTS (SELECT 1 FROM dbo.MachineShiftOccurrenceRosterOccurrence o
                JOIN dbo.MachineShiftOccurrenceRoster r ON r.MachineShiftOccurrenceRosterRowId = o.MachineShiftOccurrenceRosterRowId
                WHERE r.MachineId = @Machine AND o.ShiftScheduleAssignmentId = @Assignment
                AND o.ShiftId = @Shift AND o.ShiftStartsAtUtc = @Starts AND o.ShiftEndsAtUtc = @Ends)
                THROW 51120, 'Unknown exact shift occurrence.', 1;
            IF @Ends > TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00')
                THROW 51121, 'Shift has not ended.', 1;
            IF EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion WITH (UPDLOCK,HOLDLOCK) WHERE CompletionRevisionId = @Id)
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion WHERE CompletionRevisionId = @Id
                    AND MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment AND ShiftId = @Shift
                    AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends AND RevisionNumber = @Number
                    AND IsCompleted = @Completed AND RecordedBy COLLATE Latin1_General_100_BIN2 = @Actor
                    AND (Reason COLLATE Latin1_General_100_BIN2 = @Reason OR (Reason IS NULL AND @Reason IS NULL)))
                    THROW 51122, 'Conflicting completion retry.', 1;
                SELECT CAST(0 AS bit);
            END
            ELSE
            BEGIN
                DECLARE @Head uniqueidentifier, @HeadNumber int;
                SELECT TOP (1) @Head = CompletionRevisionId, @HeadNumber = RevisionNumber
                FROM dbo.SupervisorShiftCompletion WITH (UPDLOCK,HOLDLOCK)
                WHERE MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment AND ShiftId = @Shift
                    AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends ORDER BY RevisionNumber DESC;
                IF (@Head IS NULL AND @Expected IS NOT NULL)
                    OR (@Head IS NOT NULL AND (@Expected IS NULL OR @Head <> @Expected))
                    OR @Number <> ISNULL(@HeadNumber,0)+1
                    THROW 51123, 'Stale completion revision.', 1;
                SELECT CAST(1 AS bit);
            END
            """;
        var append = (bool)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("Missing completion head result."));
        if (append)
        {
            // A published shift cannot be reopened until canonical replacement is supported.
            // Preserve the accepted quantities rather than allowing an unpublishable correction.
            if (!revision.IsCompleted)
            {
                command.CommandText = """
                    SELECT COUNT_BIG(*) FROM dbo.SupervisorAcceptedShiftProduction
                    WHERE MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment
                        AND ShiftId = @Shift AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends;
                    """;
                if ((long)(await command.ExecuteScalarAsync(cancellationToken))! != 0)
                    throw new InvalidOperationException("Published production requires a supported correction workflow before reopening.");
            }
            // Initial supported scope: exactly one approved current declaration with an effective cycle.
            // No canonical production or metric facts are published here.
            SupervisorApprovedDemoEvidence? evidence = null;
            if (revision.IsCompleted)
            {
                evidence = await SqlServerSupervisorApprovedDemoEvidenceReader.ReadCoreAsync(connection, transaction,
                    revision.MachineId, revision.ShiftScheduleAssignmentId, revision.ShiftId,
                    revision.ShiftStartsAtUtc, revision.ShiftEndsAtUtc, cancellationToken);
                if (evidence is null || evidence.IdealCycleSeconds is null or <= 0)
                    throw new InvalidOperationException("Completion readiness not established for single-declaration scope.");
            }
            command.CommandText = """
                INSERT INTO dbo.SupervisorShiftCompletion
                    (CompletionRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                     ShiftEndsAtUtc, RevisionNumber, IsCompleted, RecordedBy, RecordedAtUtc, Reason)
                VALUES (@Id,@Machine,@Assignment,@Shift,@Starts,@Ends,@Number,@Completed,@Actor,
                    TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'),@Reason);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);
            if (evidence is not null)
            {
                command.CommandText = """
                    INSERT dbo.SupervisorCompletionEvidence
                        (CompletionRevisionId, EntryId, EvidenceId, DecisionId, GoodQuantity, RejectedQuantity, IdealCycleSeconds)
                    VALUES (@Id,@Entry,@Evidence,@Decision,@Good,@Rejected,@Cycle);
                    """;
                command.Parameters.Add("@Entry", SqlDbType.UniqueIdentifier).Value = evidence.EntryId;
                command.Parameters.Add("@Evidence", SqlDbType.UniqueIdentifier).Value = evidence.EvidenceId;
                command.Parameters.Add("@Decision", SqlDbType.UniqueIdentifier).Value = evidence.DecisionId;
                command.Parameters.Add("@Good", SqlDbType.BigInt).Value = evidence.GoodQuantity;
                command.Parameters.Add("@Rejected", SqlDbType.BigInt).Value = evidence.RejectedQuantity;
                var cycle = command.Parameters.Add("@Cycle", SqlDbType.Decimal);
                cycle.Precision = 38;
                cycle.Scale = 12;
                cycle.Value = evidence.IdealCycleSeconds!.Value;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        await transaction.CommitAsync(cancellationToken);
        return append;
    }
}
