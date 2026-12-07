using FactoryConnect.Core;

namespace FactoryConnect.Edge;

public sealed class OperationalMetricProjectionProcessingWorker(
    OperationalMetricProjectionProcessingRuntimeSet runtimes,
    ILogger<OperationalMetricProjectionProcessingWorker> logger)
    : BackgroundService
{
    private static readonly Action<ILogger, Exception?> ProcessingStarting =
        LoggerMessage.Define(
            LogLevel.Information,
            new EventId(1, nameof(ProcessingStarting)),
            "FactoryConnect operational metric projection processing starting.");

    private static readonly Action<ILogger, string, Exception?> ProcessingFailed =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(2, nameof(ProcessingFailed)),
            "Operational metric projection processor '{ProcessorId}' failed; its machine loop will retry independently.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ProcessingStarting(logger, null);

        var loops = runtimes.Runtimes
            .Select(runtime => RunRuntimeAsync(runtime, stoppingToken))
            .ToArray();

        await Task.WhenAll(loops);
    }

    private async Task RunRuntimeAsync(
        OperationalMetricProjectionProcessingRuntime runtime,
        CancellationToken stoppingToken)
    {
        var consecutiveFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await runtime.RunPollingCycleAsync(stoppingToken);
                consecutiveFailures = 0;
                if (processed > 0)
                {
                    continue;
                }
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                consecutiveFailures = Math.Min(consecutiveFailures + 1, 6);
                ProcessingFailed(logger, runtime.ProcessorId.Value, exception);
            }

            try
            {
                // Failed historical reads must not immediately compete for SQL memory again.
                // Preserve the normal polling interval as a lower bound.
                var delay = consecutiveFailures == 0
                    ? runtimes.PollingInterval
                    : TimeSpan.FromSeconds(Math.Max(runtimes.PollingInterval.TotalSeconds,
                        Math.Min(60, 5 * (1 << (consecutiveFailures - 1)))));
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
