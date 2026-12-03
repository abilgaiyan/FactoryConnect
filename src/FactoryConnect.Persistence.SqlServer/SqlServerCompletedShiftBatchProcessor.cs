namespace FactoryConnect.Persistence.SqlServer;

// A trusted coverage provider must independently reconcile each population.
// Missing coverage holds the candidate; discovery alone never authorizes publication.
public sealed class SqlServerCompletedShiftBatchProcessor(string connectionString)
{
    public sealed record VerifiedPopulation(Guid ReceiptId, Guid VerificationId, Guid PublicationId,
        long Quantity, string PopulationKey, string Qualifier, string Verifier);
    public sealed record BatchResult(int Published, int AlreadyPublished, int Held,
        SqlServerPendingCompletedShiftReader.Candidate? LastCandidate, bool HasMore);

    public async Task<BatchResult> ProcessAsync(DateTimeOffset fromUtc, DateTimeOffset beforeUtc,
        int pageSize, Func<SqlServerPendingCompletedShiftReader.Candidate, CancellationToken,
            Task<VerifiedPopulation?>> reconcile,
        DateTimeOffset? afterRecordedAtUtc = null, Guid? afterCompletionId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reconcile);
        var page = await new SqlServerPendingCompletedShiftReader(connectionString).ReadAsync(
            fromUtc, beforeUtc, pageSize, afterRecordedAtUtc, afterCompletionId, cancellationToken);
        var workflow = new SqlServerCompletedShiftProductionWorkflow(connectionString);
        int published = 0, alreadyPublished = 0, held = 0;
        foreach (var candidate in page.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var population = await reconcile(candidate, cancellationToken);
            if (population is null)
            {
                held++;
                continue;
            }
            var outcome = await workflow.ProcessVerifiedPopulationAsync(candidate.CompletionRevisionId,
                population.ReceiptId, population.VerificationId, population.PublicationId,
                population.Quantity, population.PopulationKey, population.Qualifier, population.Verifier,
                cancellationToken);
            switch (outcome)
            {
                case SqlServerCompletedShiftProductionWorkflow.Outcome.Published: published++; break;
                case SqlServerCompletedShiftProductionWorkflow.Outcome.AlreadyPublished: alreadyPublished++; break;
                default: held++; break;
            }
        }
        // Cursor is for this pass only. Subsequent passes must revisit held candidates.
        return new BatchResult(published, alreadyPublished, held, page.Items.Count == 0 ? null : page.Items[^1], page.HasMore);
    }
}
