using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Explicit supervisor-only authority. Never creates an independent verification.
public sealed class SqlServerSupervisorAuthoritativePublicationWriter(string connectionString)
{
    public const string Authority = "supervisor-authoritative-v1";

    public async Task<bool> PublishAsync(Guid completionRevisionId, CancellationToken cancellationToken = default)
    {
        if (completionRevisionId == Guid.Empty) throw new ArgumentException("Completion identity required.", nameof(completionRevisionId));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @lockResult int;
            EXEC @lockResult = sys.sp_getapplock @Resource = N'FactoryConnect.SupervisorPublicationPosition',
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @lockResult < 0 THROW 51090, 'Supervisor publication sequence unavailable.', 1;
            IF EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedShiftProduction p
                JOIN dbo.SupervisorAcceptedShiftProductionSource ps ON ps.PublicationId = p.PublicationId
                JOIN dbo.SupervisorProductionQualificationReceipt q ON q.ReceiptId = ps.ReceiptId
                WHERE p.PublicationId = @completion AND q.ReceiptId = @receipt
                    AND p.AuthorityReference = @actor AND q.AuthorityReference = @actor)
            BEGIN
                SELECT CAST(1 AS bit);
                RETURN;
            END;

            DECLARE @now datetimeoffset(7) = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00');
            INSERT dbo.SupervisorProductionQualificationReceipt
                (ReceiptId, EvidenceId, EvidenceKind, PopulationKey, MachineId,
                 ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc, ShiftEndsAtUtc,
                 ProductionOrder, PartNumber, Operation, QuantityUnit, ProducedQuantity,
                 GoodQuantity, RejectedQuantity, QualificationDecision, AuthorityReference, QualifiedAtUtc)
            SELECT @receipt, s.EvidenceId,
                   CASE WHEN r.RevisionId IS NULL THEN N'SupervisorEntry' ELSE N'SupervisorRevision' END,
                   @population, e.MachineId, e.ShiftScheduleAssignmentId, e.ShiftId,
                   e.ShiftStartsAtUtc, e.ShiftEndsAtUtc,
                   CASE WHEN r.RevisionId IS NULL THEN e.ProductionOrder ELSE r.ProductionOrder END,
                   CASE WHEN r.RevisionId IS NULL THEN e.PartNumber ELSE r.PartNumber END,
                   CASE WHEN r.RevisionId IS NULL THEN e.Operation ELSE r.Operation END,
                   N'pieces', s.GoodQuantity + s.RejectedQuantity, s.GoodQuantity, s.RejectedQuantity,
                   N'Qualified', @actor, @now
            FROM dbo.SupervisorShiftCompletion h
            JOIN dbo.SupervisorCompletionEvidence s ON s.CompletionRevisionId = h.CompletionRevisionId
            JOIN dbo.SupervisorProductionEntry e ON e.EntryId = s.EntryId
            LEFT JOIN dbo.SupervisorProductionEntryRevision r ON r.EntryId = e.EntryId AND r.RevisionId = s.EvidenceId
            LEFT JOIN dbo.SupervisorProductionEntryReview v ON v.EntryId = e.EntryId
            LEFT JOIN dbo.SupervisorProductionEntryRevisionReview rv ON rv.RevisionId = r.RevisionId
            WHERE h.CompletionRevisionId = @completion AND h.IsCompleted = 1
              AND h.MachineId = e.MachineId AND h.ShiftScheduleAssignmentId = e.ShiftScheduleAssignmentId
              AND h.ShiftId = e.ShiftId AND h.ShiftStartsAtUtc = e.ShiftStartsAtUtc AND h.ShiftEndsAtUtc = e.ShiftEndsAtUtc
              AND h.RecordedAtUtc <= @now AND h.ShiftEndsAtUtc <= h.RecordedAtUtc
              AND s.GoodQuantity <= 2147483647 AND s.RejectedQuantity <= 2147483647
              AND s.GoodQuantity + s.RejectedQuantity <= 2147483647
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion newer
                  WHERE newer.MachineId = h.MachineId AND newer.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                    AND newer.ShiftId = h.ShiftId AND newer.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                    AND newer.ShiftEndsAtUtc = h.ShiftEndsAtUtc AND newer.RevisionNumber > h.RevisionNumber)
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorProductionEntryRevision newer
                  WHERE newer.EntryId = e.EntryId AND (r.RevisionId IS NULL OR newer.RevisionNumber > r.RevisionNumber))
              AND ((r.RevisionId IS NULL AND s.EvidenceId = e.EntryId AND v.DecisionId = s.DecisionId
                    AND v.Decision = N'Approved'
                    AND e.RecordedAtUtc <= v.ReviewedAtUtc AND v.ReviewedAtUtc <= h.RecordedAtUtc
                    AND e.GoodQuantity = s.GoodQuantity AND e.RejectedQuantity = s.RejectedQuantity)
                OR (r.RevisionId IS NOT NULL AND rv.DecisionId = s.DecisionId AND rv.Decision = N'Approved'
                    
                    AND r.RevisedAtUtc <= rv.ReviewedAtUtc AND rv.ReviewedAtUtc <= h.RecordedAtUtc
                    AND r.GoodQuantity = s.GoodQuantity AND r.RejectedQuantity = s.RejectedQuantity))
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorProductionEntry other WHERE other.MachineId = h.MachineId AND other.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId AND other.ShiftId = h.ShiftId AND other.ShiftStartsAtUtc = h.ShiftStartsAtUtc AND other.ShiftEndsAtUtc = h.ShiftEndsAtUtc AND other.EntryId <> e.EntryId)
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedShiftProduction p WHERE p.MachineId = h.MachineId AND p.ShiftStartsAtUtc < h.ShiftEndsAtUtc AND p.ShiftEndsAtUtc > h.ShiftStartsAtUtc)
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorProductionQualificationReceipt q
                  WHERE q.EvidenceId = s.EvidenceId AND q.EvidenceKind =
                    CASE WHEN r.RevisionId IS NULL THEN N'SupervisorEntry' ELSE N'SupervisorRevision' END);
            
            IF @@ROWCOUNT <> 1
            BEGIN
                SELECT CAST(0 AS bit);
                RETURN;
            END;
            INSERT dbo.SupervisorAcceptedShiftProduction
                (PublicationId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc, ShiftEndsAtUtc,
                 ProductionOrder, PartNumber, Operation, QuantityUnit, AcceptedProducedQuantity, Coverage, AuthorityReference, PublishedAtUtc)
            SELECT @completion, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc, ShiftEndsAtUtc,
                ProductionOrder, PartNumber, Operation, QuantityUnit, ProducedQuantity, N'Complete', @actor, @now
            FROM dbo.SupervisorProductionQualificationReceipt WHERE ReceiptId = @receipt;
            INSERT dbo.SupervisorAcceptedShiftProductionSource (PublicationId, ReceiptId) VALUES (@completion, @receipt);
            UPDATE dbo.SupervisorAcceptedShiftProduction SET SupervisorSourcePosition =
                (SELECT ISNULL(MAX(SupervisorSourcePosition), 0) + 1 FROM dbo.SupervisorAcceptedShiftProduction)
                WHERE PublicationId = @completion;
            SELECT CAST(1 AS bit);
            """;
        command.Parameters.Add("@completion", SqlDbType.UniqueIdentifier).Value = completionRevisionId;
        command.Parameters.Add("@receipt", SqlDbType.UniqueIdentifier).Value = completionRevisionId;
        command.Parameters.Add("@population", SqlDbType.NVarChar, 200).Value = "supervisor:" + completionRevisionId.ToString("D");
        command.Parameters.Add("@actor", SqlDbType.NVarChar, 200).Value = Authority;
        var published = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        if (published) await transaction.CommitAsync(cancellationToken);
        else await transaction.RollbackAsync(cancellationToken);
        return published;
    }
}
