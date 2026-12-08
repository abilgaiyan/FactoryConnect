using FactoryConnect.Core;

namespace FactoryConnect.Edge;

public sealed class ProductionMetricInputProcessingWorker(
    ProductionMetricInputRuntimeSet runtimes,
    ILogger<ProductionMetricInputProcessingWorker> logger)
    : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> ProducerFailed =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(1, nameof(ProducerFailed)),
            "Production metric-input processor '{ProcessorId}' failed; its loop will retry independently.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var activityLoops = runtimes.ActivityRuntimes
            .Select(runtime => RunActivityAsync(runtime, stoppingToken));
        var quantityLoops = runtimes.QuantityRuntimes
            .Select(runtime => RunQuantityAsync(runtime, stoppingToken));

        await Task.WhenAll(activityLoops.Concat(quantityLoops));
    }

    private async Task RunActivityAsync(
        ProductionContextProcessingRuntime runtime,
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
                ProducerFailed(logger, runtime.ProcessorId.Value, exception);
            }

            if (!await DelayAsync(consecutiveFailures, stoppingToken))
            {
                break;
            }
        }
    }

    private async Task RunQuantityAsync(
        ProductionQuantityFactProcessingRuntime runtime,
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
                ProducerFailed(logger, runtime.ProcessorId.Value, exception);
            }

            if (!await DelayAsync(consecutiveFailures, stoppingToken))
            {
                break;
            }
        }
    }

    private async Task<bool> DelayAsync(int consecutiveFailures, CancellationToken stoppingToken)
    {
        try
        {
            var delay = consecutiveFailures == 0
                ? runtimes.PollingInterval
                : TimeSpan.FromSeconds(Math.Max(runtimes.PollingInterval.TotalSeconds,
                    Math.Min(60, 5 * (1 << (consecutiveFailures - 1)))));
            await Task.Delay(delay, stoppingToken);
            return true;
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
