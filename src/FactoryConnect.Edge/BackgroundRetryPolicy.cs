namespace FactoryConnect.Edge;

internal static class BackgroundRetryPolicy
{
    internal static TimeSpan GetDelay(TimeSpan pollingInterval, int consecutiveFailures)
    {
        if (consecutiveFailures <= 0)
            return pollingInterval;
        var seconds = Math.Min(60, 5 * (1 << (Math.Min(consecutiveFailures, 6) - 1)));
        return TimeSpan.FromSeconds(Math.Max(pollingInterval.TotalSeconds, seconds));
    }
}
