namespace FactoryConnect.Persistence.SqlServer;

/// <summary>
/// Runs one persisted request serially under a single session claim. No discovery,
/// scheduling or automatic verification. Completion describes execution only.
/// </summary>
internal sealed class SqlServerHistoricalVerificationRequestRunner(string connectionString)
{
    private readonly SqlServerHistoricalVerificationLifecycle _lifecycle = new(connectionString);

    public async Task<VerificationProgress> RunAsync(Guid requestId, CancellationToken stoppingToken = default)
    {
        stoppingToken.ThrowIfCancellationRequested();
        await using var owner = await _lifecycle.TryClaimAsync(requestId, stoppingToken);
        // Another session may own it, or the claim operation may have acknowledged cancellation.
        if (owner is null) return await _lifecycle.ReadAsync(requestId, stoppingToken);

        while (true)
        {
            stoppingToken.ThrowIfCancellationRequested();
            VerificationBatchExecution batch;
            try
            {
                batch = await owner.ExecuteNextBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // SQL lock cancellation is not an administrator instruction.
                var current = await owner.ReadAsync(stoppingToken);
                if (current.State != VerificationExecutionState.CancellationRequested) throw;
                return await owner.AcknowledgeCancellationAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested &&
                error is InvalidDataException or InvalidOperationException)
            {
                // Invalid persisted selections and ambiguous replay must not loop forever.
                // The lifecycle gives a recorded cancellation priority over failure.
                var final = await owner.FailAsync(stoppingToken);
                if (final.State == VerificationExecutionState.Cancelled) return final;
                throw;
            }

            // Disposing the claim on shutdown leaves durable progress for recovery.
            // Never convert an interrupted finalization into a second terminal event.
            stoppingToken.ThrowIfCancellationRequested();
            if (batch.Selection.NextTargetOrdinal is null)
                return await owner.CompleteAsync(stoppingToken);
        }
    }
}
