using FactoryConnect.Core;

namespace FactoryConnect.Edge;

public sealed class MetricAggregationProcessingWorker(
    MetricAggregationProcessingRuntimeSet runtimes,
    ILogger<MetricAggregationProcessingWorker> logger)
    : BackgroundService
{
    private static readonly Action<ILogger, Exception?> AggregationStarting =
        LoggerMessage.Define(
            LogLevel.Information,
            new EventId(1, nameof(AggregationStarting)),
            "FactoryConnect metric aggregation processing starting.");

    private static readonly Action<ILogger, string, Exception?> AggregationFailed =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(2, nameof(AggregationFailed)),
            "Metric aggregation processor '{ProcessorId}' failed; its machine loop will retry independently.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        AggregationStarting(logger, null);

        var loops = runtimes.Runtimes
            .Select(runtime => RunRuntimeAsync(runtime, stoppingToken))
            .ToArray();

        await Task.WhenAll(loops);
    }

    private async Task RunRuntimeAsync(
        MetricAggregationProcessingRuntime runtime,
        CancellationToken stoppingToken)
    {
        var consecutiveFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await runtime.RunCycleAsync(stoppingToken);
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
                AggregationFailed(logger, runtime.ProcessorId.Value, exception);
            }

            try
            {
                // Match projection retry pacing without delaying healthy machine loops.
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
