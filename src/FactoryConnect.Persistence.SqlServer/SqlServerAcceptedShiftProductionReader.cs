using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>
/// Read-only projection of an explicitly published accepted shift production fact.
/// This reader never qualifies historical metric inputs or supervisor declarations.
/// </summary>
public sealed record AcceptedShiftProductionRead(
    Guid PublicationId, Guid MachineId, string ShiftScheduleAssignmentId,
    string ShiftId, DateTimeOffset ShiftStartsAtUtc, DateTimeOffset ShiftEndsAtUtc,
    string? ProductionOrder, string? PartNumber, string? Operation,
    string QuantityUnit, long AcceptedProducedQuantity, string Coverage,
    string AuthorityReference, DateTimeOffset PublishedAtUtc);

public sealed class SqlServerAcceptedShiftProductionReader
{
    private readonly string _connectionString;

    public SqlServerAcceptedShiftProductionReader(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public async Task<AcceptedShiftProductionRead?> ReadAsync(
        Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc,
        CancellationToken cancellationToken = default)
    {
        Validate(machineId, assignmentId, shiftId, startsAtUtc, endsAtUtc);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return await ReadCoreAsync(connection, null, machineId, assignmentId, shiftId, startsAtUtc, endsAtUtc, cancellationToken);
    }

    internal static async Task<AcceptedShiftProductionRead?> ReadCoreAsync(SqlConnection connection, SqlTransaction? transaction,
        Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = ReadSql;
            command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = machineId;
            command.Parameters.Add("@Assignment", SqlDbType.NVarChar, 200).Value = assignmentId;
            command.Parameters.Add("@Shift", SqlDbType.NVarChar, 200).Value = shiftId;
            command.Parameters.Add("@Starts", SqlDbType.DateTimeOffset).Value = startsAtUtc;
            command.Parameters.Add("@Ends", SqlDbType.DateTimeOffset).Value = endsAtUtc;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await MaterializeAsync(reader, cancellationToken);

        }
        catch (SqlException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(
                "Accepted shift production read was cancelled.",
                exception,
                cancellationToken);
        }
    }

    public async Task<IReadOnlyList<AcceptedShiftProductionRead?>> ReadManyAsync(
        IReadOnlyList<(Guid MachineId, string AssignmentId, string ShiftId,
            DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc)> requests,
        CancellationToken cancellationToken = default)
    {
        var snapshot = ValidateAndSnapshotRequests(
            requests, cancellationToken);

        if (snapshot.Length == 0)
            return [];

        try
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            return await ReadManyAsync(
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


    private static (Guid MachineId, string AssignmentId, string ShiftId, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc)[] ValidateAndSnapshotRequests(
        IReadOnlyList<(Guid MachineId, string AssignmentId, string ShiftId, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc)> requests,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshot = requests.ToArray();

        foreach (var request in snapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Validate(request.MachineId, request.AssignmentId, request.ShiftId,
                request.StartsAtUtc, request.EndsAtUtc);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return snapshot;
    }
    internal static async Task<IReadOnlyList<AcceptedShiftProductionRead?>> ReadManyAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IReadOnlyList<(Guid MachineId, string AssignmentId, string ShiftId,
            DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc)> requests,
        CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = ValidateAndSnapshotRequests(
                requests, cancellationToken);

            if (snapshot.Length == 0)
                return [];

            var results = new Dictionary<(Guid, string, string, DateTimeOffset, DateTimeOffset),
                AcceptedShiftProductionRead?>();
            foreach (var batch in snapshot.Distinct().Chunk(128))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var statements = new string[batch.Length];
                for (var i = 0; i < batch.Length; i++)
                {
                    var suffix = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var request = batch[i];
                    statements[i] = ReadSql.Replace("@Machine", "@Machine" + suffix, StringComparison.Ordinal)
                        .Replace("@Assignment", "@Assignment" + suffix, StringComparison.Ordinal)
                        .Replace("@Shift", "@Shift" + suffix, StringComparison.Ordinal)
                        .Replace("@Starts", "@Starts" + suffix, StringComparison.Ordinal)
                        .Replace("@Ends", "@Ends" + suffix, StringComparison.Ordinal);
                    command.Parameters.Add("@Machine" + suffix, SqlDbType.UniqueIdentifier).Value = request.MachineId;
                    command.Parameters.Add("@Assignment" + suffix, SqlDbType.NVarChar, 200).Value = request.AssignmentId;
                    command.Parameters.Add("@Shift" + suffix, SqlDbType.NVarChar, 200).Value = request.ShiftId;
                    command.Parameters.Add("@Starts" + suffix, SqlDbType.DateTimeOffset).Value = request.StartsAtUtc;
                    command.Parameters.Add("@Ends" + suffix, SqlDbType.DateTimeOffset).Value = request.EndsAtUtc;
                }
                command.CommandText = string.Join("\n", statements);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                for (var i = 0; i < batch.Length; i++)
                {
                    results.Add(batch[i], await MaterializeAsync(reader, cancellationToken));
                    var next = await reader.NextResultAsync(cancellationToken);
                    if (next != (i + 1 < batch.Length))
                        throw new InvalidOperationException("Accepted production batch result alignment failed.");
                }
            }
            return snapshot.Select(request => results[request]).ToArray();

        }
        catch (SqlException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(
                "Accepted shift production read was cancelled.",
                exception,
                cancellationToken);
        }
    }

    private static void Validate(Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc)
    {
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) ||
            string.IsNullOrWhiteSpace(shiftId) || assignmentId.Length > 200 ||
            shiftId.Length > 200 || startsAtUtc.Offset != TimeSpan.Zero ||
            endsAtUtc.Offset != TimeSpan.Zero || endsAtUtc <= startsAtUtc)
            throw new ArgumentException("Invalid exact shift occurrence.");
    }

    private const string ReadSql = """
            SELECT PublicationId, MachineId, ShiftScheduleAssignmentId, ShiftId,
                   ShiftStartsAtUtc, ShiftEndsAtUtc, ProductionOrder, PartNumber,
                   Operation, QuantityUnit, AcceptedProducedQuantity, Coverage,
                   AuthorityReference, PublishedAtUtc
            FROM dbo.SupervisorAcceptedShiftProduction
            WHERE MachineId = @Machine AND ShiftScheduleAssignmentId = @Assignment
              AND DATALENGTH(ShiftScheduleAssignmentId) = DATALENGTH(@Assignment)
              AND ShiftId = @Shift
              AND DATALENGTH(ShiftId) = DATALENGTH(@Shift)
              AND ShiftStartsAtUtc = @Starts AND ShiftEndsAtUtc = @Ends;
            """;

    private static async Task<AcceptedShiftProductionRead?> MaterializeAsync(
        SqlDataReader reader, CancellationToken cancellationToken)
    {
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var result = new AcceptedShiftProductionRead(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
            reader.GetFieldValue<DateTimeOffset>(4), reader.GetFieldValue<DateTimeOffset>(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetString(9), reader.GetInt64(10), reader.GetString(11),
            reader.GetString(12), reader.GetFieldValue<DateTimeOffset>(13));
        if (await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("Conflicting accepted shift production publications.");
        if (result.PublicationId == Guid.Empty || result.AcceptedProducedQuantity < 0 ||
            result.Coverage != "Complete" || string.IsNullOrWhiteSpace(result.AuthorityReference) ||
            string.IsNullOrWhiteSpace(result.QuantityUnit))
            throw new InvalidOperationException("Accepted shift production publication is invalid or incomplete.");
        return result;
    }
}
