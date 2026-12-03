using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Trusted orchestration seam. The caller must independently establish population
// reconciliation and complete coverage before invoking this workflow.
public sealed class SqlServerCompletedShiftProductionWorkflow(string connectionString)
{
    public enum Outcome { Published, AlreadyPublished, Held }

    public async Task<Outcome> ProcessVerifiedPopulationAsync(Guid completionRevisionId,
        Guid receiptId, Guid verificationId, Guid publicationId, long verifiedQuantity,
        string populationKey, string qualifier, string verifier, CancellationToken cancellationToken = default)
    {
        if (completionRevisionId == Guid.Empty || receiptId == Guid.Empty ||
            verificationId == Guid.Empty || publicationId == Guid.Empty || verifiedQuantity < 0 ||
            string.IsNullOrWhiteSpace(populationKey) || string.IsNullOrWhiteSpace(qualifier) ||
            string.IsNullOrWhiteSpace(verifier) || populationKey.Length > 200 ||
            qualifier.Length > 200 || verifier.Length > 200 ||
            populationKey != populationKey.Trim() || qualifier != qualifier.Trim() ||
            verifier != verifier.Trim() || string.Equals(qualifier, verifier, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Exact workflow identities and independent authorities required.");

        // Stable caller-supplied identities are required across retries. Never adopt
        // a receipt or verification belonging to another workflow.
        if (!await MatchesCompletionQuantityAsync()) return Outcome.Held;
        var state = await ReadStateAsync();
        if (state.Published) return Outcome.AlreadyPublished;
        if (!state.Qualified)
        {
            await new SqlServerSupervisorQualificationWriter(connectionString).QualifyCompletedAsync(
                completionRevisionId, receiptId, populationKey, qualifier, cancellationToken);
            state = await ReadStateAsync();
            if (!state.Qualified) return Outcome.Held;
        }
        if (!state.Verified)
        {
            await new SqlServerSupervisorVerificationWriter(connectionString).VerifyCompletedAsync(
                completionRevisionId, receiptId, verificationId, verifiedQuantity, populationKey, verifier, cancellationToken);
            state = await ReadStateAsync();
            if (!state.Verified) return Outcome.Held;
        }
        if (state.Published) return Outcome.AlreadyPublished;
        try
        {
            if (await new SqlServerVerifiedSupervisorPublicationWriter(connectionString).PublishCompletedAsync(
                completionRevisionId, receiptId, verificationId, publicationId, qualifier, verifier, cancellationToken))
                return Outcome.Published;
        }
        catch (SqlException ex) when (ex.Number is 51039 or 51040 or 51041 or 2601 or 2627)
        {
            // A concurrent publisher may have won. Only the exact persisted workflow
            // is a successful retry; a conflicting publication must remain held.
            return (await ReadStateAsync()).Published ? Outcome.AlreadyPublished : Outcome.Held;
        }
        return (await ReadStateAsync()).Published ? Outcome.AlreadyPublished : Outcome.Held;

        async Task<bool> MatchesCompletionQuantityAsync()
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT_BIG(*) FROM dbo.SupervisorCompletionEvidence
                WHERE CompletionRevisionId = @completion AND GoodQuantity + RejectedQuantity = @quantity;
                """;
            command.Parameters.Add("@completion", SqlDbType.UniqueIdentifier).Value = completionRevisionId;
            command.Parameters.Add("@quantity", SqlDbType.BigInt).Value = verifiedQuantity;
            return (long)(await command.ExecuteScalarAsync(cancellationToken))! == 1;
        }

        async Task<(bool Qualified, bool Verified, bool Published)> ReadStateAsync()
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT CAST(CASE WHEN q.ReceiptId IS NOT NULL THEN 1 ELSE 0 END AS bit),
                       CAST(CASE WHEN v.VerificationId IS NOT NULL THEN 1 ELSE 0 END AS bit),
                       CAST(CASE WHEN p.PublicationId IS NOT NULL AND v.VerificationId IS NOT NULL THEN 1 ELSE 0 END AS bit)
                FROM dbo.SupervisorShiftCompletion h
                JOIN dbo.SupervisorCompletionEvidence s ON s.CompletionRevisionId = h.CompletionRevisionId
                    AND s.GoodQuantity + s.RejectedQuantity = @quantity
                LEFT JOIN dbo.SupervisorProductionQualificationReceipt q ON q.ReceiptId = @receipt
                    AND q.EvidenceId = s.EvidenceId AND q.PopulationKey = @population
                    AND q.QualificationDecision = N'Qualified' AND q.QuantityUnit = N'pieces'
                    AND q.EvidenceKind = CASE WHEN s.EvidenceId = s.EntryId THEN N'SupervisorEntry' ELSE N'SupervisorRevision' END
                    AND q.AuthorityReference = @qualifier AND q.ProducedQuantity = @quantity
                    AND q.GoodQuantity = s.GoodQuantity AND q.RejectedQuantity = s.RejectedQuantity
                    AND q.MachineId = h.MachineId AND q.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                    AND q.ShiftId = h.ShiftId AND q.ShiftStartsAtUtc = h.ShiftStartsAtUtc AND q.ShiftEndsAtUtc = h.ShiftEndsAtUtc
                    AND q.QualifiedAtUtc >= h.RecordedAtUtc
                LEFT JOIN dbo.SupervisorAcceptedProductionVerification v ON v.ReceiptId = q.ReceiptId
                    AND v.VerificationId = @verification AND v.AuthorityReference = @verifier
                    AND v.VerifiedProducedQuantity = @quantity AND v.Coverage = N'Complete'
                LEFT JOIN dbo.SupervisorAcceptedShiftProductionSource p ON p.ReceiptId = q.ReceiptId
                    AND p.PublicationId = @publication
                WHERE h.CompletionRevisionId = @completion AND h.IsCompleted = 1
                    AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion newer
                        WHERE newer.MachineId = h.MachineId AND newer.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                        AND newer.ShiftId = h.ShiftId AND newer.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                        AND newer.ShiftEndsAtUtc = h.ShiftEndsAtUtc AND newer.RevisionNumber > h.RevisionNumber);
                """;
            command.Parameters.Add("@completion", SqlDbType.UniqueIdentifier).Value = completionRevisionId;
            command.Parameters.Add("@receipt", SqlDbType.UniqueIdentifier).Value = receiptId;
            command.Parameters.Add("@verification", SqlDbType.UniqueIdentifier).Value = verificationId;
            command.Parameters.Add("@publication", SqlDbType.UniqueIdentifier).Value = publicationId;
            command.Parameters.Add("@quantity", SqlDbType.BigInt).Value = verifiedQuantity;
            command.Parameters.Add("@population", SqlDbType.NVarChar, 200).Value = populationKey;
            command.Parameters.Add("@qualifier", SqlDbType.NVarChar, 200).Value = qualifier;
            command.Parameters.Add("@verifier", SqlDbType.NVarChar, 200).Value = verifier;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await reader.ReadAsync(cancellationToken)
                ? (reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2))
                : (false, false, false);
        }
    }
}
