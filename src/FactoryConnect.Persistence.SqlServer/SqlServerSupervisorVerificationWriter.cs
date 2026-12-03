using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Persistence seam for a trusted independent verifier, not a supervisor-facing operation.
// The caller must establish complete coverage and population reconciliation independently.
public sealed class SqlServerSupervisorVerificationWriter(string connectionString)
{
    public async Task<bool> VerifyAsync(Guid receiptId, Guid verificationId, long verifiedQuantity,
        string populationKey, string authorityReference, Guid? expectedMachineId = null, string? independentActor = null, CancellationToken cancellationToken = default)
    {
        if (receiptId == Guid.Empty || verificationId == Guid.Empty || verifiedQuantity < 0)
            throw new ArgumentException("Valid verification identity and quantity required.");
        ArgumentException.ThrowIfNullOrWhiteSpace(populationKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(authorityReference);
        if (populationKey.Length > 200 || authorityReference.Length > 200 ||
            populationKey != populationKey.Trim() || authorityReference != authorityReference.Trim())
            throw new ArgumentException("Invalid verification reference.");

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @now datetimeoffset(7) = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00');
            INSERT dbo.SupervisorAcceptedProductionVerification
                (VerificationId, ReceiptId, VerifiedProducedQuantity, Coverage, AuthorityReference, VerifiedAtUtc)
            SELECT @verification, q.ReceiptId, @quantity, N'Complete', @authority, @now
            FROM dbo.SupervisorProductionQualificationReceipt q
            JOIN dbo.SupervisorProductionEntryRevision r ON r.RevisionId = q.EvidenceId
            JOIN dbo.SupervisorProductionEntry e ON e.EntryId = r.EntryId
            JOIN dbo.SupervisorProductionEntryRevisionReview v ON v.RevisionId = r.RevisionId
            WHERE q.ReceiptId = @receipt AND q.EvidenceKind = N'SupervisorRevision'
              AND (@machine IS NULL OR e.MachineId = @machine)
              AND (@actor IS NULL OR (e.EnteredBy <> @actor AND r.RevisedBy <> @actor AND v.ReviewedBy <> @actor))
              AND q.QualificationDecision = N'Qualified' AND q.QuantityUnit = N'pieces'
              AND q.PopulationKey = @population AND q.AuthorityReference <> @authority
              AND q.ProducedQuantity = @quantity AND q.GoodQuantity = r.GoodQuantity
              AND q.RejectedQuantity = r.RejectedQuantity
              AND q.MachineId = e.MachineId AND q.ShiftScheduleAssignmentId = e.ShiftScheduleAssignmentId
              AND q.ShiftId = e.ShiftId AND q.ShiftStartsAtUtc = e.ShiftStartsAtUtc
              AND q.ShiftEndsAtUtc = e.ShiftEndsAtUtc AND q.ProductionOrder = r.ProductionOrder
              AND q.PartNumber = r.PartNumber AND q.Operation = r.Operation
              AND v.Decision = N'Approved' AND r.RevisedAtUtc <= v.ReviewedAtUtc
              AND v.ReviewedAtUtc <= q.QualifiedAtUtc AND q.QualifiedAtUtc <= @now
              AND e.ShiftEndsAtUtc <= q.QualifiedAtUtc
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorProductionEntryRevision newer
                  WHERE newer.EntryId = e.EntryId AND newer.RevisionNumber > r.RevisionNumber)
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedProductionVerification existing
                  WHERE existing.ReceiptId = q.ReceiptId);
            """;
        command.Parameters.Add("@receipt", SqlDbType.UniqueIdentifier).Value = receiptId;
        command.Parameters.Add("@verification", SqlDbType.UniqueIdentifier).Value = verificationId;
        command.Parameters.Add("@quantity", SqlDbType.BigInt).Value = verifiedQuantity;
        command.Parameters.Add("@population", SqlDbType.NVarChar, 200).Value = populationKey;
        command.Parameters.Add("@authority", SqlDbType.NVarChar, 200).Value = authorityReference;
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = (object?)expectedMachineId ?? DBNull.Value;
        command.Parameters.Add("@actor", SqlDbType.NVarChar, 200).Value = (object?)independentActor ?? DBNull.Value;
        var inserted = await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return inserted == 1;
    }

    public async Task<bool> VerifyOriginalAsync(Guid receiptId, Guid verificationId, long verifiedQuantity,
        string populationKey, string authorityReference, Guid? expectedMachineId = null, string? independentActor = null, CancellationToken cancellationToken = default)
    {
        if (receiptId == Guid.Empty || verificationId == Guid.Empty || verifiedQuantity < 0)
            throw new ArgumentException("Valid verification identity and quantity required.");
        ArgumentException.ThrowIfNullOrWhiteSpace(independentActor);
        if (independentActor.Length > 200 || independentActor != independentActor.Trim())
            throw new ArgumentException("Invalid independent actor.");
        ArgumentException.ThrowIfNullOrWhiteSpace(populationKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(authorityReference);
        if (populationKey.Length > 200 || authorityReference.Length > 200 ||
            populationKey != populationKey.Trim() || authorityReference != authorityReference.Trim())
            throw new ArgumentException("Invalid verification reference.");

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @now datetimeoffset(7) = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00');
            INSERT dbo.SupervisorAcceptedProductionVerification
                (VerificationId, ReceiptId, VerifiedProducedQuantity, Coverage, AuthorityReference, VerifiedAtUtc)
            SELECT @verification, q.ReceiptId, @quantity, N'Complete', @authority, @now
            FROM dbo.SupervisorProductionQualificationReceipt q
            JOIN dbo.SupervisorProductionEntry e ON e.EntryId = q.EvidenceId
            JOIN dbo.SupervisorProductionEntryReview v ON v.EntryId = e.EntryId
            WHERE q.ReceiptId = @receipt AND q.EvidenceKind = N'SupervisorEntry'
              AND (@machine IS NULL OR e.MachineId = @machine)
              AND (@actor IS NULL OR (e.EnteredBy <> @actor AND v.ReviewedBy <> @actor))
              AND q.QualificationDecision = N'Qualified' AND q.QuantityUnit = N'pieces'
              AND q.PopulationKey = @population AND q.AuthorityReference <> @authority
              AND q.AuthorityReference <> @actor
              AND q.ProducedQuantity = @quantity AND q.GoodQuantity = e.GoodQuantity
              AND q.RejectedQuantity = e.RejectedQuantity
              AND q.MachineId = e.MachineId AND q.ShiftScheduleAssignmentId = e.ShiftScheduleAssignmentId
              AND q.ShiftId = e.ShiftId AND q.ShiftStartsAtUtc = e.ShiftStartsAtUtc
              AND q.ShiftEndsAtUtc = e.ShiftEndsAtUtc AND q.ProductionOrder = e.ProductionOrder
              AND q.PartNumber = e.PartNumber AND q.Operation = e.Operation
              AND v.Decision = N'Approved' AND e.RecordedAtUtc <= v.ReviewedAtUtc
              AND v.ReviewedAtUtc <= q.QualifiedAtUtc AND q.QualifiedAtUtc <= @now
              AND e.ShiftEndsAtUtc <= q.QualifiedAtUtc
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorProductionEntryRevision newer
                  WHERE newer.EntryId = e.EntryId)
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedProductionVerification existing
                  WHERE existing.ReceiptId = q.ReceiptId);
            """;
        command.Parameters.Add("@receipt", SqlDbType.UniqueIdentifier).Value = receiptId;
        command.Parameters.Add("@verification", SqlDbType.UniqueIdentifier).Value = verificationId;
        command.Parameters.Add("@quantity", SqlDbType.BigInt).Value = verifiedQuantity;
        command.Parameters.Add("@population", SqlDbType.NVarChar, 200).Value = populationKey;
        command.Parameters.Add("@authority", SqlDbType.NVarChar, 200).Value = authorityReference;
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = (object?)expectedMachineId ?? DBNull.Value;
        command.Parameters.Add("@actor", SqlDbType.NVarChar, 200).Value = (object?)independentActor ?? DBNull.Value;
        var inserted = await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return inserted == 1;
    }

    // Trusted verifier must independently establish complete coverage and reconciliation.
    public async Task<bool> VerifyCompletedAsync(Guid completionRevisionId, Guid receiptId, Guid verificationId,
        long verifiedQuantity, string populationKey, string independentActor, CancellationToken cancellationToken = default)
    {
        if (completionRevisionId == Guid.Empty || receiptId == Guid.Empty || verificationId == Guid.Empty || verifiedQuantity < 0)
            throw new ArgumentException("Exact completion and receipt identities are required.");
        ArgumentException.ThrowIfNullOrWhiteSpace(populationKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(independentActor);
        if (populationKey.Length > 200 || independentActor.Length > 200 ||
            populationKey != populationKey.Trim() || independentActor != independentActor.Trim())
            throw new ArgumentException("Invalid population or authority reference.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @now datetimeoffset(7) = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00');
            INSERT dbo.SupervisorAcceptedProductionVerification
                (VerificationId, ReceiptId, VerifiedProducedQuantity, Coverage, AuthorityReference, VerifiedAtUtc)
            SELECT @verification, q.ReceiptId, @quantity, N'Complete', @actor, @now
            FROM dbo.SupervisorShiftCompletion h
            JOIN dbo.SupervisorCompletionEvidence s ON s.CompletionRevisionId = h.CompletionRevisionId
            JOIN dbo.SupervisorProductionEntry e ON e.EntryId = s.EntryId
            LEFT JOIN dbo.SupervisorProductionEntryRevision r ON r.EntryId = e.EntryId AND r.RevisionId = s.EvidenceId
            LEFT JOIN dbo.SupervisorProductionEntryReview v ON v.EntryId = e.EntryId
            LEFT JOIN dbo.SupervisorProductionEntryRevisionReview rv ON rv.RevisionId = r.RevisionId
            JOIN dbo.SupervisorProductionQualificationReceipt q ON q.ReceiptId = @receipt
                AND q.EvidenceId = s.EvidenceId
                AND q.EvidenceKind = CASE WHEN r.RevisionId IS NULL THEN N'SupervisorEntry' ELSE N'SupervisorRevision' END
            WHERE q.QualificationDecision = N'Qualified' AND q.QuantityUnit = N'pieces'
              AND q.PopulationKey = @population AND q.AuthorityReference <> @actor
              AND q.ProducedQuantity = @quantity AND q.GoodQuantity = s.GoodQuantity
              AND q.RejectedQuantity = s.RejectedQuantity AND @quantity = s.GoodQuantity + s.RejectedQuantity
              AND q.MachineId = h.MachineId AND q.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
              AND q.ShiftId = h.ShiftId AND q.ShiftStartsAtUtc = h.ShiftStartsAtUtc AND q.ShiftEndsAtUtc = h.ShiftEndsAtUtc
              AND q.QualifiedAtUtc >= h.RecordedAtUtc AND q.QualifiedAtUtc <= @now
              AND EXISTS (SELECT q.ProductionOrder, q.PartNumber, q.Operation
                  INTERSECT SELECT CASE WHEN r.RevisionId IS NULL THEN e.ProductionOrder ELSE r.ProductionOrder END,
                  CASE WHEN r.RevisionId IS NULL THEN e.PartNumber ELSE r.PartNumber END,
                  CASE WHEN r.RevisionId IS NULL THEN e.Operation ELSE r.Operation END)
              AND h.CompletionRevisionId = @completion AND h.IsCompleted = 1
              AND h.MachineId = e.MachineId AND h.ShiftScheduleAssignmentId = e.ShiftScheduleAssignmentId
              AND h.ShiftId = e.ShiftId AND h.ShiftStartsAtUtc = e.ShiftStartsAtUtc AND h.ShiftEndsAtUtc = e.ShiftEndsAtUtc
              AND h.RecordedAtUtc <= @now AND e.EnteredBy <> @actor
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion newer
                  WHERE newer.MachineId = h.MachineId AND newer.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                    AND newer.ShiftId = h.ShiftId AND newer.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                    AND newer.ShiftEndsAtUtc = h.ShiftEndsAtUtc AND newer.RevisionNumber > h.RevisionNumber)
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorProductionEntryRevision newer
                  WHERE newer.EntryId = e.EntryId AND (r.RevisionId IS NULL OR newer.RevisionNumber > r.RevisionNumber))
              AND ((r.RevisionId IS NULL AND s.EvidenceId = e.EntryId AND v.DecisionId = s.DecisionId
                    AND v.Decision = N'Approved' AND v.ReviewedBy <> @actor
                    AND e.RecordedAtUtc <= v.ReviewedAtUtc AND v.ReviewedAtUtc <= h.RecordedAtUtc
                    AND e.GoodQuantity = s.GoodQuantity AND e.RejectedQuantity = s.RejectedQuantity)
                OR (r.RevisionId IS NOT NULL AND rv.DecisionId = s.DecisionId AND rv.Decision = N'Approved'
                    AND r.RevisedBy <> @actor AND rv.ReviewedBy <> @actor
                    AND r.RevisedAtUtc <= rv.ReviewedAtUtc AND rv.ReviewedAtUtc <= h.RecordedAtUtc
                    AND r.GoodQuantity = s.GoodQuantity AND r.RejectedQuantity = s.RejectedQuantity))
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedProductionVerification existing WHERE existing.ReceiptId = q.ReceiptId);
            """;
        command.Parameters.Add("@completion", SqlDbType.UniqueIdentifier).Value = completionRevisionId;
        command.Parameters.Add("@verification", SqlDbType.UniqueIdentifier).Value = verificationId;
        command.Parameters.Add("@quantity", SqlDbType.BigInt).Value = verifiedQuantity;
        command.Parameters.Add("@receipt", SqlDbType.UniqueIdentifier).Value = receiptId;
        command.Parameters.Add("@population", SqlDbType.NVarChar, 200).Value = populationKey;
        command.Parameters.Add("@actor", SqlDbType.NVarChar, 200).Value = independentActor;
        var inserted = await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return inserted == 1;
    }
}
