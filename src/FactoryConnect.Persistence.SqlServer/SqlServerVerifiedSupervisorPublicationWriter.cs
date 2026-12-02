using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Trusted workflow seam. Does not establish independent verifier identity or canonical admission.
public sealed class SqlServerVerifiedSupervisorPublicationWriter(string connectionString)
{
    public Task<bool> PublishAsync(Guid receiptId, Guid verificationId, Guid publicationId,
        Guid? expectedMachineId = null, string? expectedQualifier = null, string? expectedVerifier = null,
        CancellationToken cancellationToken = default) =>
        PublishCoreAsync(receiptId, verificationId, publicationId, expectedMachineId, expectedQualifier, expectedVerifier, null, cancellationToken);

    public Task<bool> PublishCompletedAsync(Guid completionRevisionId, Guid receiptId, Guid verificationId,
        Guid publicationId, string expectedQualifier, string expectedVerifier, CancellationToken cancellationToken = default)
    {
        if (completionRevisionId == Guid.Empty || string.IsNullOrWhiteSpace(expectedQualifier) ||
            string.IsNullOrWhiteSpace(expectedVerifier) || expectedQualifier.Length > 200 || expectedVerifier.Length > 200 ||
            expectedQualifier != expectedQualifier.Trim() || expectedVerifier != expectedVerifier.Trim() || expectedQualifier == expectedVerifier)
            throw new ArgumentException("Exact completion and independent authorities required.");
        return PublishCoreAsync(receiptId, verificationId, publicationId, null, expectedQualifier, expectedVerifier, completionRevisionId, cancellationToken);
    }

    private async Task<bool> PublishCoreAsync(Guid receiptId, Guid verificationId, Guid publicationId,
        Guid? expectedMachineId, string? expectedQualifier, string? expectedVerifier, Guid? completionRevisionId,
        CancellationToken cancellationToken)
    {
        if (receiptId == Guid.Empty || verificationId == Guid.Empty || publicationId == Guid.Empty)
            throw new ArgumentException("Exact receipt, verification and publication identities required.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT_BIG(*)
            FROM dbo.SupervisorProductionQualificationReceipt q WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.SupervisorAcceptedProductionVerification v ON v.ReceiptId = q.ReceiptId
            LEFT JOIN dbo.SupervisorProductionEntryRevision r ON q.EvidenceKind = N'SupervisorRevision' AND r.RevisionId = q.EvidenceId
            JOIN dbo.SupervisorProductionEntry e ON e.EntryId = CASE WHEN q.EvidenceKind = N'SupervisorEntry' THEN q.EvidenceId ELSE r.EntryId END
            LEFT JOIN dbo.SupervisorProductionEntryRevisionReview review ON review.RevisionId = r.RevisionId
            LEFT JOIN dbo.SupervisorProductionEntryReview originalReview ON originalReview.EntryId = e.EntryId
            WHERE q.ReceiptId = @receipt AND v.VerificationId = @verification
              AND (@machine IS NULL OR e.MachineId = @machine)
              AND (@qualifier IS NULL OR q.AuthorityReference = @qualifier)
              AND (@verifier IS NULL OR v.AuthorityReference = @verifier)
              AND q.EvidenceKind IN (N'SupervisorRevision', N'SupervisorEntry') AND q.QualificationDecision = N'Qualified'
              AND q.QuantityUnit = N'pieces' AND v.Coverage = N'Complete'
              AND q.AuthorityReference <> v.AuthorityReference
              AND q.ProducedQuantity = v.VerifiedProducedQuantity
              AND q.GoodQuantity = CASE WHEN r.RevisionId IS NULL THEN e.GoodQuantity ELSE r.GoodQuantity END
              AND q.RejectedQuantity = CASE WHEN r.RevisionId IS NULL THEN e.RejectedQuantity ELSE r.RejectedQuantity END
              AND q.MachineId = e.MachineId AND q.ShiftScheduleAssignmentId = e.ShiftScheduleAssignmentId
              AND q.ShiftId = e.ShiftId AND q.ShiftStartsAtUtc = e.ShiftStartsAtUtc
              AND q.ShiftEndsAtUtc = e.ShiftEndsAtUtc AND q.ProductionOrder = COALESCE(r.ProductionOrder,e.ProductionOrder)
              AND q.PartNumber = COALESCE(r.PartNumber,e.PartNumber) AND q.Operation = COALESCE(r.Operation,e.Operation)
              AND CASE WHEN r.RevisionId IS NULL THEN originalReview.Decision ELSE review.Decision END = N'Approved'
              AND COALESCE(r.RevisedAtUtc,e.RecordedAtUtc) <= CASE WHEN r.RevisionId IS NULL THEN originalReview.ReviewedAtUtc ELSE review.ReviewedAtUtc END
              AND CASE WHEN r.RevisionId IS NULL THEN originalReview.ReviewedAtUtc ELSE review.ReviewedAtUtc END <= q.QualifiedAtUtc AND e.ShiftEndsAtUtc <= q.QualifiedAtUtc
              AND q.QualifiedAtUtc <= v.VerifiedAtUtc
              AND v.VerifiedAtUtc <= TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00')
              AND (@completion IS NULL OR EXISTS (
                  SELECT 1 FROM dbo.SupervisorShiftCompletion h WITH (UPDLOCK,HOLDLOCK)
                  JOIN dbo.SupervisorCompletionEvidence s ON s.CompletionRevisionId = h.CompletionRevisionId
                  WHERE h.CompletionRevisionId = @completion AND h.IsCompleted = 1
                    AND h.MachineId = q.MachineId AND h.ShiftScheduleAssignmentId = q.ShiftScheduleAssignmentId
                    AND h.ShiftId = q.ShiftId AND h.ShiftStartsAtUtc = q.ShiftStartsAtUtc AND h.ShiftEndsAtUtc = q.ShiftEndsAtUtc
                    AND s.EntryId = e.EntryId AND s.EvidenceId = q.EvidenceId
                    AND s.DecisionId = CASE WHEN r.RevisionId IS NULL THEN originalReview.DecisionId ELSE review.DecisionId END
                    AND s.GoodQuantity = q.GoodQuantity AND s.RejectedQuantity = q.RejectedQuantity
                    AND h.RecordedAtUtc <= q.QualifiedAtUtc
                    AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion newer
                        WHERE newer.MachineId = h.MachineId AND newer.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                          AND newer.ShiftId = h.ShiftId AND newer.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                          AND newer.ShiftEndsAtUtc = h.ShiftEndsAtUtc AND newer.RevisionNumber > h.RevisionNumber)))
              AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorProductionEntryRevision newer
                  WHERE newer.EntryId = e.EntryId AND (r.RevisionId IS NULL OR newer.RevisionNumber > r.RevisionNumber));
            """;
        command.Parameters.Add("@completion", SqlDbType.UniqueIdentifier).Value = (object?)completionRevisionId ?? DBNull.Value;
        command.Parameters.Add("@receipt", SqlDbType.UniqueIdentifier).Value = receiptId;
        command.Parameters.Add("@verification", SqlDbType.UniqueIdentifier).Value = verificationId;
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = (object?)expectedMachineId ?? DBNull.Value;
        command.Parameters.Add("@qualifier", SqlDbType.NVarChar, 200).Value = (object?)expectedQualifier ?? DBNull.Value;
        command.Parameters.Add("@verifier", SqlDbType.NVarChar, 200).Value = (object?)expectedVerifier ?? DBNull.Value;
        if ((long)(await command.ExecuteScalarAsync(cancellationToken))! != 1)
        {
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        await using var publish = new SqlCommand("dbo.PublishSupervisorAcceptedProduction", connection, transaction)
        {
            CommandType = CommandType.StoredProcedure
        };
        publish.Parameters.Add("@ReceiptId", SqlDbType.UniqueIdentifier).Value = receiptId;
        publish.Parameters.Add("@VerificationId", SqlDbType.UniqueIdentifier).Value = verificationId;
        publish.Parameters.Add("@PublicationId", SqlDbType.UniqueIdentifier).Value = publicationId;
        await publish.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
