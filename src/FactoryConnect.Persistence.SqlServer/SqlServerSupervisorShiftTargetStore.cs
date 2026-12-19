using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>
/// Immutable planning target revision. This is not production quantity or OEE evidence.
/// </summary>
public sealed record SupervisorShiftTargetRevision(
    Guid TargetRevisionId, Guid MachineId, string ShiftScheduleAssignmentId,
    string ShiftId, DateTimeOffset ShiftStartsAtUtc, DateTimeOffset ShiftEndsAtUtc,
    int RevisionNumber, decimal TargetQuantity, string QuantityUnit,
    string? ProductionOrder, string? PartNumber, string? Operation,
    string? RevisionReason, string EnteredBy, DateTimeOffset RecordedAtUtc);

/// <summary>SQL-backed exact-occurrence planning revisions with serialized head checks.</summary>
public sealed class SqlServerSupervisorShiftTargetStore
{
    private readonly string _connectionString;

    public SqlServerSupervisorShiftTargetStore(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    /// <returns>True if appended; false for an identical retry of the same revision ID.</returns>
    /// <exception cref="InvalidOperationException">Unknown roster occurrence, stale head, or conflicting retry.</exception>
    public async Task<bool> AppendAsync(SupervisorShiftTargetRevision revision,
        Guid? expectedHeadRevisionId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(revision);
        Validate(revision);

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            -- The machine and exact shift occurrence must belong to the commissioned roster.
            IF NOT EXISTS (
                SELECT 1
                FROM dbo.MachineShiftOccurrenceRosterOccurrence AS o WITH (HOLDLOCK)
                INNER JOIN dbo.MachineShiftOccurrenceRoster AS r WITH (HOLDLOCK)
                    ON r.MachineShiftOccurrenceRosterRowId = o.MachineShiftOccurrenceRosterRowId
                WHERE r.MachineId = @Machine
                  AND o.ShiftScheduleAssignmentId = @Assignment
                  AND o.ShiftId = @Shift
                  AND o.ShiftStartsAtUtc = @Starts
                  AND o.ShiftEndsAtUtc = @Ends)
                THROW 51100, 'Exact machine shift occurrence not present in roster.', 1;

            -- A stable application lock serializes even the first revision (empty key range).
            DECLARE @LockResult int;
            EXEC @LockResult = sp_getapplock
                @Resource = @LockKey, @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @LockResult < 0 THROW 51101, 'Shift target revision lock unavailable.', 1;

            IF EXISTS (SELECT 1 FROM dbo.SupervisorShiftTarget WHERE TargetRevisionId = @RevisionId)
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM dbo.SupervisorShiftTarget
                    WHERE TargetRevisionId = @RevisionId AND MachineId = @Machine
                      AND ShiftScheduleAssignmentId = @Assignment AND ShiftId = @Shift
                      AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends
                      AND RevisionNumber = @Number AND TargetQuantity = @Quantity
                      AND QuantityUnit = @Unit AND EnteredBy = @Actor
                      AND ((ProductionOrder = @Order) OR (ProductionOrder IS NULL AND @Order IS NULL))
                      AND ((PartNumber = @Part) OR (PartNumber IS NULL AND @Part IS NULL))
                      AND ((Operation = @Operation) OR (Operation IS NULL AND @Operation IS NULL))
                      AND ((RevisionReason = @Reason) OR (RevisionReason IS NULL AND @Reason IS NULL)))
                    THROW 51102, 'Revision ID reused with different target contents.', 1;
                SELECT CAST(0 AS bit);
            END
            ELSE
            BEGIN
                -- Hold the completion head/range until this write commits.
                IF (SELECT TOP (1) IsCompleted FROM dbo.SupervisorShiftCompletion WITH (UPDLOCK, HOLDLOCK)
                    WHERE MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment
                    AND ShiftId = @Shift AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends
                    ORDER BY RevisionNumber DESC) = 1
                    THROW 51103, 'Shift is completed; reopen before editing.', 1;

                DECLARE @Head uniqueidentifier, @HeadNumber int;
                SELECT TOP (1) @Head = TargetRevisionId, @HeadNumber = RevisionNumber
                FROM dbo.SupervisorShiftTarget WITH (UPDLOCK, HOLDLOCK)
                WHERE MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment
                  AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends
                ORDER BY RevisionNumber DESC;

                IF (@Head IS NULL AND @Expected IS NOT NULL)
                    OR (@Head IS NOT NULL AND (@Expected IS NULL OR @Head <> @Expected))
                    OR @Number <> ISNULL(@HeadNumber, 0) + 1
                    THROW 51103, 'Stale shift target revision head.', 1;

                INSERT INTO dbo.SupervisorShiftTarget
                    (TargetRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId,
                     ShiftStartsAtUtc, ShiftEndsAtUtc, RevisionNumber, TargetQuantity,
                     QuantityUnit, ProductionOrder, PartNumber, Operation, RevisionReason,
                     EnteredBy, RecordedAtUtc)
                VALUES (@RevisionId, @Machine, @Assignment, @Shift, @Starts, @Ends,
                        @Number, @Quantity, @Unit, @Order, @Part, @Operation,
                        @Reason, @Actor, @Recorded);
                SELECT CAST(1 AS bit);
            END
            """;
        AddParameters(command, revision);
        command.Parameters.Add("@Expected", SqlDbType.UniqueIdentifier).Value =
            (object?)expectedHeadRevisionId ?? DBNull.Value;
        // SQL application lock resources have a 255-character limit; hash the exact
        // binary identity to avoid truncation collisions.
        var identity = $"{revision.MachineId:N}|{revision.ShiftScheduleAssignmentId}|{revision.ShiftStartsAtUtc:O}|{revision.ShiftEndsAtUtc:O}";
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(identity));
        command.Parameters.Add("@LockKey", SqlDbType.NVarChar, 255).Value =
            "SupervisorShiftTarget:" + Convert.ToHexString(hash);
        var inserted = (bool)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidDataException("Target append returned no result."));
        await transaction.CommitAsync(cancellationToken);
        return inserted;
    }

    public async Task<IReadOnlyList<SupervisorShiftTargetRevision>> ListAsync(
        Guid machineId, string assignmentId, DateTimeOffset startsAtUtc,
        DateTimeOffset endsAtUtc, CancellationToken cancellationToken = default)
    {
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) ||
            assignmentId.Length > 200 || startsAtUtc.Offset != TimeSpan.Zero ||
            endsAtUtc.Offset != TimeSpan.Zero || endsAtUtc <= startsAtUtc)
            throw new ArgumentException("Invalid exact shift occurrence.");
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TargetRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId,
                   ShiftStartsAtUtc, ShiftEndsAtUtc, RevisionNumber, TargetQuantity,
                   QuantityUnit, ProductionOrder, PartNumber, Operation, RevisionReason,
                   EnteredBy, RecordedAtUtc
            FROM dbo.SupervisorShiftTarget
            WHERE MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment
              AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends
            ORDER BY RevisionNumber ASC;
            """;
        command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = machineId;
        AddText(command, "@Assignment", assignmentId, 200);
        command.Parameters.Add("@Starts", SqlDbType.DateTimeOffset).Value = startsAtUtc;
        command.Parameters.Add("@Ends", SqlDbType.DateTimeOffset).Value = endsAtUtc;
        var result = new List<SupervisorShiftTargetRevision>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new SupervisorShiftTargetRevision(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4),
                reader.GetFieldValue<DateTimeOffset>(5), reader.GetInt32(6),
                reader.GetDecimal(7), reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.GetString(13), reader.GetFieldValue<DateTimeOffset>(14)));
        return result;
    }

    public async Task<IReadOnlyList<IReadOnlyList<SupervisorShiftTargetRevision>>> ListManyAsync(
        IReadOnlyList<(Guid MachineId, string AssignmentId, DateTimeOffset StartsAtUtc,
            DateTimeOffset EndsAtUtc)> requests, CancellationToken cancellationToken = default)
    {
        var snapshot = ValidateAndSnapshotRequests(
            requests, cancellationToken);

        if (snapshot.Length == 0)
            return [];

        try
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            return await ListManyAsync(
                connection, null, snapshot, cancellationToken);
        }
        catch (SqlException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(
                "Historical evidence batch read was cancelled.",
                exception,
                cancellationToken);
        }
    }


    private static (Guid MachineId, string AssignmentId, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc)[] ValidateAndSnapshotRequests(
        IReadOnlyList<(Guid MachineId, string AssignmentId, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc)> requests,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshot = requests.ToArray();

        foreach (var key in snapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (key.MachineId == Guid.Empty || string.IsNullOrWhiteSpace(key.AssignmentId) ||
                key.AssignmentId.Length > 200 || key.StartsAtUtc.Offset != TimeSpan.Zero ||
                key.EndsAtUtc.Offset != TimeSpan.Zero || key.EndsAtUtc <= key.StartsAtUtc)
                throw new ArgumentException("Invalid exact shift occurrence.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return snapshot;
    }
    internal static async Task<IReadOnlyList<IReadOnlyList<SupervisorShiftTargetRevision>>> ListManyAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IReadOnlyList<(Guid MachineId, string AssignmentId, DateTimeOffset StartsAtUtc,
            DateTimeOffset EndsAtUtc)> requests, CancellationToken cancellationToken)
    {
        var snapshot = ValidateAndSnapshotRequests(
            requests, cancellationToken);

        if (snapshot.Length == 0)
            return [];

        var results = new Dictionary<(Guid, string, DateTimeOffset, DateTimeOffset),
            IReadOnlyList<SupervisorShiftTargetRevision>>();
        foreach (var batch in snapshot.Distinct().Chunk(128))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var statements = new List<string>();
            for (var i = 0; i < batch.Length; i++)
            {
                var key = batch[i];
                statements.Add($"""
                SELECT TargetRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId,
                       ShiftStartsAtUtc, ShiftEndsAtUtc, RevisionNumber, TargetQuantity,
                       QuantityUnit, ProductionOrder, PartNumber, Operation, RevisionReason,
                       EnteredBy, RecordedAtUtc
                FROM dbo.SupervisorShiftTarget
                WHERE MachineId = @Machine{i} AND ShiftScheduleAssignmentId = @Assignment{i}
                  AND ShiftStartsAtUtc = @Starts{i} AND ShiftEndsAtUtc = @Ends{i}
                ORDER BY RevisionNumber ASC;
                """);
                command.Parameters.Add($"@Machine{i}", SqlDbType.UniqueIdentifier).Value = key.MachineId;
                AddText(command, $"@Assignment{i}", key.AssignmentId, 200);
                command.Parameters.Add($"@Starts{i}", SqlDbType.DateTimeOffset).Value = key.StartsAtUtc;
                command.Parameters.Add($"@Ends{i}", SqlDbType.DateTimeOffset).Value = key.EndsAtUtc;
            }
            command.CommandText = string.Join("\n", statements);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            for (var i = 0; i < batch.Length; i++)
            {
                if (i > 0 && !await reader.NextResultAsync(cancellationToken))
                    throw new InvalidOperationException("Missing target batch result set.");
                var result = new List<SupervisorShiftTargetRevision>();
                while (await reader.ReadAsync(cancellationToken))
                    result.Add(new SupervisorShiftTargetRevision(
                        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                        reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4),
                        reader.GetFieldValue<DateTimeOffset>(5), reader.GetInt32(6),
                        reader.GetDecimal(7), reader.GetString(8),
                        reader.IsDBNull(9) ? null : reader.GetString(9),
                        reader.IsDBNull(10) ? null : reader.GetString(10),
                        reader.IsDBNull(11) ? null : reader.GetString(11),
                        reader.IsDBNull(12) ? null : reader.GetString(12),
                        reader.GetString(13), reader.GetFieldValue<DateTimeOffset>(14)));
                results.Add(batch[i], result.ToArray());
            }
            if (await reader.NextResultAsync(cancellationToken))
                throw new InvalidOperationException("Unexpected target batch result set.");
        }
        return snapshot.Select(key => results[key]).ToArray();
    }

    public async Task<SupervisorShiftTargetRevision?> ReadCurrentAsync(
        Guid machineId, string assignmentId, DateTimeOffset startsAtUtc,
        DateTimeOffset endsAtUtc, string shiftId, DateTimeOffset asOfUtc, CancellationToken cancellationToken = default)
    {
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) ||
            assignmentId.Length > 200 || startsAtUtc.Offset != TimeSpan.Zero ||
            endsAtUtc.Offset != TimeSpan.Zero || endsAtUtc <= startsAtUtc)
            throw new ArgumentException("Invalid exact shift occurrence.");
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (1) TargetRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId,
                   ShiftStartsAtUtc, ShiftEndsAtUtc, RevisionNumber, TargetQuantity,
                   QuantityUnit, ProductionOrder, PartNumber, Operation, RevisionReason,
                   EnteredBy, RecordedAtUtc
            FROM dbo.SupervisorShiftTarget
            WHERE MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment
              AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends
              AND ShiftId COLLATE Latin1_General_100_BIN2 = @Shift COLLATE Latin1_General_100_BIN2
              AND DATALENGTH(ShiftId) = DATALENGTH(@Shift)
              AND ShiftScheduleAssignmentId COLLATE Latin1_General_100_BIN2 = @Assignment COLLATE Latin1_General_100_BIN2
              AND DATALENGTH(ShiftScheduleAssignmentId) = DATALENGTH(@Assignment)
              AND RecordedAtUtc <= @AsOf
            ORDER BY RevisionNumber DESC;
            """;
        command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = machineId;
        AddText(command, "@Assignment", assignmentId, 200);
        command.Parameters.Add("@Starts", SqlDbType.DateTimeOffset).Value = startsAtUtc;
        command.Parameters.Add("@Ends", SqlDbType.DateTimeOffset).Value = endsAtUtc;
        AddText(command, "@Shift", shiftId, 200);
        command.Parameters.Add("@AsOf", SqlDbType.DateTimeOffset).Value = asOfUtc;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
            return new SupervisorShiftTargetRevision(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4),
                reader.GetFieldValue<DateTimeOffset>(5), reader.GetInt32(6),
                reader.GetDecimal(7), reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.GetString(13), reader.GetFieldValue<DateTimeOffset>(14));
        return null;
    }

    private static void Validate(SupervisorShiftTargetRevision r)
    {
        if (r.TargetRevisionId == Guid.Empty || r.MachineId == Guid.Empty ||
            r.RevisionNumber < 1 || r.TargetQuantity < 0 ||
            decimal.Round(r.TargetQuantity, 3) != r.TargetQuantity ||
            r.TargetQuantity >= 1000000000000000m ||
            r.ShiftStartsAtUtc.Offset != TimeSpan.Zero ||
            r.ShiftEndsAtUtc.Offset != TimeSpan.Zero ||
            r.RecordedAtUtc.Offset != TimeSpan.Zero ||
            r.ShiftEndsAtUtc <= r.ShiftStartsAtUtc ||
            r.ShiftEndsAtUtc - r.ShiftStartsAtUtc > TimeSpan.FromDays(1))
            throw new ArgumentException("Invalid target revision identity, quantity or UTC interval.");
        Required(r.ShiftScheduleAssignmentId, 200);
        Required(r.ShiftId, 200);
        Required(r.QuantityUnit, 50);
        Required(r.EnteredBy, 200);
        Optional(r.ProductionOrder, 200);
        Optional(r.PartNumber, 200);
        Optional(r.Operation, 200);
        Optional(r.RevisionReason, 2000);
        if (r.RevisionNumber > 1) Required(r.RevisionReason, 2000);
    }

    private static void Required(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > max)
            throw new ArgumentException("Required target field missing or too long.");
    }

    private static void Optional(string? value, int max)
    {
        if (value?.Length > max) throw new ArgumentException("Target field too long.");
    }

    private static void AddText(SqlCommand command, string name, string? value, int max) =>
        command.Parameters.Add(name, SqlDbType.NVarChar, max).Value =
            (object?)value ?? DBNull.Value;

    private static void AddParameters(SqlCommand command, SupervisorShiftTargetRevision r)
    {
        command.Parameters.Add("@RevisionId", SqlDbType.UniqueIdentifier).Value = r.TargetRevisionId;
        command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = r.MachineId;
        AddText(command, "@Assignment", r.ShiftScheduleAssignmentId, 200);
        AddText(command, "@Shift", r.ShiftId, 200);
        command.Parameters.Add("@Starts", SqlDbType.DateTimeOffset).Value = r.ShiftStartsAtUtc;
        command.Parameters.Add("@Ends", SqlDbType.DateTimeOffset).Value = r.ShiftEndsAtUtc;
        command.Parameters.Add("@Number", SqlDbType.Int).Value = r.RevisionNumber;
        var quantity = command.Parameters.Add("@Quantity", SqlDbType.Decimal);
        quantity.Precision = 18;
        quantity.Scale = 3;
        quantity.Value = r.TargetQuantity;
        AddText(command, "@Unit", r.QuantityUnit, 50);
        AddText(command, "@Order", r.ProductionOrder, 200);
        AddText(command, "@Part", r.PartNumber, 200);
        AddText(command, "@Operation", r.Operation, 200);
        AddText(command, "@Reason", r.RevisionReason, 2000);
        AddText(command, "@Actor", r.EnteredBy, 200);
        command.Parameters.Add("@Recorded", SqlDbType.DateTimeOffset).Value = r.RecordedAtUtc;
    }
}
