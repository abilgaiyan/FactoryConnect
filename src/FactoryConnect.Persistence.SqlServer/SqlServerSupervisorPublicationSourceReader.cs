using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed class SqlServerSupervisorPublicationSourceReader(string connectionString)
{
    public sealed record Publication(ObservationPosition Position, Guid PublicationId,
        string AssignmentId, string ShiftId, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc,
        string ProductionOrder, string PartNumber, string Operation,
        int GoodQuantity, int RejectedQuantity, decimal IdealCycleSeconds);

    public async Task<IReadOnlyList<Publication>> ReadAsync(MachineId machineId,
        ObservationPosition? afterPosition, int batchSize, CancellationToken cancellationToken = default)
    {
        if (machineId.IsEmpty) throw new ArgumentException("Machine identity required.", nameof(machineId));
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 1000);
        var after = checked((long)(afterPosition?.Value ?? 0));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var result = await ReadCoreAsync(connection, transaction, machineId, after, batchSize, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    internal static async Task<IReadOnlyList<Publication>> ReadCoreAsync(SqlConnection connection,
        SqlTransaction transaction, MachineId machineId, long after, int batchSize, Guid? publicationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        const string readSql = """
            SELECT TOP (@limit) p.SupervisorSourcePosition, p.PublicationId,
                p.ShiftScheduleAssignmentId, p.ShiftId, p.ShiftStartsAtUtc, p.ShiftEndsAtUtc,
                p.ProductionOrder, p.PartNumber, p.Operation,
                s.GoodQuantity, s.RejectedQuantity, s.IdealCycleSeconds,
                p.AcceptedProducedQuantity
            FROM dbo.SupervisorAcceptedShiftProduction p
            LEFT JOIN dbo.SupervisorAcceptedShiftProductionSource ps ON ps.PublicationId = p.PublicationId
                AND ps.ReceiptId = p.PublicationId
            LEFT JOIN dbo.SupervisorProductionQualificationReceipt q ON q.ReceiptId = ps.ReceiptId
                AND q.AuthorityReference = p.AuthorityReference AND q.QualificationDecision = N'Qualified'
                AND q.QuantityUnit = N'pieces' AND q.ProducedQuantity = p.AcceptedProducedQuantity
                AND q.MachineId = p.MachineId
                AND q.ShiftScheduleAssignmentId = p.ShiftScheduleAssignmentId AND q.ShiftId = p.ShiftId
                AND q.ShiftStartsAtUtc = p.ShiftStartsAtUtc AND q.ShiftEndsAtUtc = p.ShiftEndsAtUtc
                AND q.ProductionOrder = p.ProductionOrder AND q.PartNumber = p.PartNumber AND q.Operation = p.Operation
            LEFT JOIN dbo.SupervisorShiftCompletion h ON h.CompletionRevisionId = p.PublicationId
                AND h.IsCompleted = 1 AND h.MachineId = p.MachineId
                AND h.ShiftScheduleAssignmentId = p.ShiftScheduleAssignmentId AND h.ShiftId = p.ShiftId
                AND h.ShiftStartsAtUtc = p.ShiftStartsAtUtc AND h.ShiftEndsAtUtc = p.ShiftEndsAtUtc
                AND h.RecordedAtUtc <= q.QualifiedAtUtc AND q.QualifiedAtUtc <= p.PublishedAtUtc
                AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion newer
                    WHERE newer.MachineId = h.MachineId AND newer.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                    AND newer.ShiftId = h.ShiftId AND newer.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                    AND newer.ShiftEndsAtUtc = h.ShiftEndsAtUtc AND newer.RevisionNumber > h.RevisionNumber)
            LEFT JOIN dbo.SupervisorCompletionEvidence s ON s.CompletionRevisionId = h.CompletionRevisionId
                AND s.EvidenceId = q.EvidenceId AND s.GoodQuantity = q.GoodQuantity AND s.RejectedQuantity = q.RejectedQuantity
                AND p.Coverage = N'Complete' AND p.QuantityUnit = N'pieces'
            WHERE p.MachineId = @machine AND p.AuthorityReference = @authority
                AND p.SupervisorSourcePosition > @after
            """;
        command.CommandText = publicationId is null
            ? readSql + "\nORDER BY p.SupervisorSourcePosition;"
            : readSql + "\nAND p.PublicationId = @publication ORDER BY p.SupervisorSourcePosition;";
        command.Parameters.Add("@limit", SqlDbType.Int).Value = batchSize;
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId.Value;
        command.Parameters.Add("@authority", SqlDbType.NVarChar, 200).Value = SqlServerSupervisorAuthoritativePublicationWriter.Authority;
        command.Parameters.Add("@after", SqlDbType.BigInt).Value = after;
        if (publicationId is not null)
            command.Parameters.Add("@publication", SqlDbType.UniqueIdentifier).Value = publicationId.Value;
        var result = new List<Publication>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                if (reader.IsDBNull(9) || reader.IsDBNull(10) || reader.IsDBNull(11))
                    throw new InvalidDataException("Supervisor publication has no valid frozen completion.");
                var position = reader.GetInt64(0);
                var good = checked((int)reader.GetInt64(9));
                var rejected = checked((int)reader.GetInt64(10));
                var cycle = reader.GetSqlDecimal(11).Value;
                if (position <= after || good < 0 || rejected < 0 || cycle <= 0 ||
                    checked(good + rejected) != reader.GetInt64(12))
                    throw new InvalidDataException("Invalid supervisor publication operands or position.");
                result.Add(new Publication(new ObservationPosition(checked((ulong)position)), reader.GetGuid(1),
                    reader.GetString(2), reader.GetString(3), reader.GetDateTimeOffset(4), reader.GetDateTimeOffset(5),
                    reader.GetString(6), reader.GetString(7), reader.GetString(8), good, rejected, cycle));
                after = position;
            }
        }
        return result;
    }
}
