using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Read frozen completion operands linked to an accepted publication.
// This is not itself a canonical reference-time fact writer.
public sealed class SqlServerCompletedShiftIdealTimeReader(string connectionString)
{
    public sealed record Evidence(Guid PublicationId, Guid CompletionRevisionId,
        long ProducedQuantity, decimal IdealCycleSeconds, decimal IdealProductionSeconds,
        long GoodQuantity, long RejectedQuantity);

    public async Task<Evidence?> ReadAsync(Guid publicationId, CancellationToken cancellationToken = default)
    {
        if (publicationId == Guid.Empty) throw new ArgumentException("Publication identity required.", nameof(publicationId));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT h.CompletionRevisionId, p.AcceptedProducedQuantity, s.IdealCycleSeconds, s.GoodQuantity, s.RejectedQuantity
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
            WHERE p.PublicationId = @publication AND p.Coverage = N'Complete'
                AND p.QuantityUnit = N'pieces' AND q.QuantityUnit = N'pieces'
                AND q.QualificationDecision = N'Qualified'
                AND q.EvidenceKind IN (N'SupervisorEntry', N'SupervisorRevision')
                AND p.AcceptedProducedQuantity = q.ProducedQuantity
                AND q.ProducedQuantity = s.GoodQuantity + s.RejectedQuantity
                AND h.IsCompleted = 1 AND h.RecordedAtUtc <= q.QualifiedAtUtc
                AND q.QualifiedAtUtc <= p.PublishedAtUtc
                AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion newer
                    WHERE newer.MachineId = h.MachineId AND newer.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                    AND newer.ShiftId = h.ShiftId AND newer.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                    AND newer.ShiftEndsAtUtc = h.ShiftEndsAtUtc AND newer.RevisionNumber > h.RevisionNumber);
            """;
        command.Parameters.Add("@publication", SqlDbType.UniqueIdentifier).Value = publicationId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var completion = reader.GetGuid(0);
        var quantity = reader.GetInt64(1);
        var sqlCycle = reader.GetSqlDecimal(2);
        decimal cycle;
        try { cycle = sqlCycle.Value; }
        catch (OverflowException) { return null; }
        var good = reader.GetInt64(3);
        var rejected = reader.GetInt64(4);
        if (await reader.ReadAsync(cancellationToken)) return null;
        if (quantity < 0 || cycle <= 0 || good < 0 || rejected < 0 || good > quantity || rejected != quantity - good) return null;
        // SQL decimal(38,12) and bigint can exceed the CLR decimal product range.
        if (quantity != 0 && cycle > decimal.MaxValue / quantity) return null;
        try { return new Evidence(publicationId, completion, quantity, cycle, quantity * cycle, good, rejected); }
        catch (OverflowException) { return null; }
    }
}
