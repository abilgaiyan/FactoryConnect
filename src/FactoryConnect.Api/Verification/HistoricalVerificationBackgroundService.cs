using FactoryConnect.Abstractions;

namespace FactoryConnect.Api.Verification;

/// <summary>One sequential incremental verification loop; no reporting authority is changed.</summary>
internal sealed class HistoricalVerificationBackgroundService(
    HistoricalVerificationWorkerOptions options,
    IHostApplicationLifetime lifetime,
    TimeProvider clock,
    Func<int, DateTimeOffset, CancellationToken, Task<IReadOnlyList<HistoricalVerificationIdentity>>> discover,
    Func<IReadOnlyList<HistoricalVerificationIdentity>, CancellationToken,
        Task<IReadOnlyList<HistoricalVerificationAttempt>>> execute,
    ILogger<HistoricalVerificationBackgroundService> logger) : BackgroundService
{
    private static readonly Action<ILogger, Exception?> Started =
        LoggerMessage.Define(LogLevel.Information, new EventId(1, nameof(Started)),
            "Independent historical verification started.");
    private static readonly Action<ILogger, Exception?> DiscoveryFailed =
        LoggerMessage.Define(LogLevel.Error, new EventId(2, nameof(DiscoveryFailed)),
            "Historical verification discovery failed; the next cycle will retry.");
    private static readonly Action<ILogger, string, Exception?> BatchFailed =
        LoggerMessage.Define<string>(LogLevel.Error, new EventId(3, nameof(BatchFailed)),
            "Historical verification batch failed for processor {Processor}; durable work remains authoritative.");
    private static readonly Action<ILogger, string, string, HistoricalVerificationOutcome, Exception?> NonVerified =
        LoggerMessage.Define<string, string, HistoricalVerificationOutcome>(LogLevel.Warning,
            new EventId(4, nameof(NonVerified)),
            "Historical verification completed for processor {Processor}, result {ResultId}, outcome {Outcome}.");
    private static readonly Action<ILogger, int, int, int, Exception?> CycleCompleted =
        LoggerMessage.Define<int, int, int>(LogLevel.Information, new EventId(5, nameof(CycleCompleted)),
            "Historical verification cycle: discovered {Discovered}, durable attempts returned {Attempts}, failed batches {FailedBatches}.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // ApiPersistenceStartup runs before app.RunAsync; additionally wait for
        // the host's successful startup notification. Nothing is read on startup failure.
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        var token = shutdown.Token;
        try
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (lifetime.ApplicationStarted.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), ready))
                await ready.Task.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            Started(logger, null);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await RunCycleAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    DiscoveryFailed(logger, exception);
                }

                // Fixed delay after completion: no timer backlog or overlapping cycles.
                await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), clock, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The executor owns rollback and any already-started durable attempt write.
        }
    }

    private async Task RunCycleAsync(CancellationToken token)
    {
        var work = await discover(options.DiscoveryLimit, clock.GetUtcNow(), token);
        if (work.Count > options.DiscoveryLimit)
            throw new InvalidDataException("Historical verification discovery exceeded its requested limit.");
        var attempts = 0;
        var failedBatches = 0;
        // Group by the complete exact cut, not just the numeric revision or machine.
        foreach (var group in work.GroupBy(item => (item.ProcessorId, item.SourceCut, item.VerificationContract)))
        {
            foreach (var batch in group.Chunk(options.BatchSize))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var completed = await execute(batch, token);
                    attempts += completed.Count;
                    foreach (var attempt in completed)
                    {
                        if (attempt.Outcome != HistoricalVerificationOutcome.Verified)
                            NonVerified(logger, attempt.Identity.ProcessorId.Value,
                                attempt.Identity.Publication.ResultId!, attempt.Outcome, null);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    failedBatches++;
                    BatchFailed(logger, group.Key.ProcessorId.Value, exception);
                    // Other processors/cuts can still progress; next discovery uses
                    // the existing durable terminal status and retry eligibility.
                }
            }
        }
        if (work.Count != 0) CycleCompleted(logger, work.Count, attempts, failedBatches, null);
    }
}
