namespace FactoryConnect.Core;

/// <summary>
/// Classifies transient failures and waits before retrying observation or checkpoint reads,
/// or reconciling an uncertain checkpoint commit. Never retries processor execution.
/// </summary>
public interface IObservationReadRetryPolicy
{
    bool ShouldRetry(Exception exception);
    Task DelayAsync(Exception exception, CancellationToken cancellationToken);
}
