using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Uses already resolved break-excluded calendar intervals and qualified non-running
/// activity for a single machine. Requires exact agreement with published planned and loss durations.</summary>
public static class DowntimeCalendarIntersection
{
    public static IReadOnlyList<LossInterval>? Calculate(
        DateTimeOffset shiftStart, DateTimeOffset shiftEnd,
        IReadOnlyList<PlannedProductionInterval> planned,
        IReadOnlyList<LossInterval> nonRunning,
        decimal expectedPlannedSeconds, decimal expectedLossSeconds)
    {
        ArgumentNullException.ThrowIfNull(planned);
        ArgumentNullException.ThrowIfNull(nonRunning);
        static bool Valid(DateTimeOffset a, DateTimeOffset b) =>
            a.Offset == TimeSpan.Zero && b.Offset == TimeSpan.Zero && a < b;
        static decimal Seconds(LossInterval x) => (decimal)(x.End-x.Start).Ticks / TimeSpan.TicksPerSecond;
        LossInterval? Clip(DateTimeOffset a, DateTimeOffset b)
        {
            var start = a > shiftStart ? a : shiftStart;
            var end = b < shiftEnd ? b : shiftEnd;
            return start < end ? new(start,end) : null;
        }
        if (!Valid(shiftStart,shiftEnd) || expectedPlannedSeconds < 0 ||
            expectedLossSeconds < 0 || expectedLossSeconds > expectedPlannedSeconds ||
            planned.Any(x => !Valid(x.StartsAtUtc,x.EndsAtUtc)) ||
            nonRunning.Any(x => !Valid(x.Start,x.End)))
            return null;
        var windows = planned.Select(x => Clip(x.StartsAtUtc,x.EndsAtUtc))
            .OfType<LossInterval>().OrderBy(x => x.Start).ToArray();
        var activity = nonRunning.Select(x => Clip(x.Start,x.End))
            .OfType<LossInterval>().OrderBy(x => x.Start).ToArray();
        if (windows.Zip(windows.Skip(1)).Any(x => x.First.End > x.Second.Start) ||
            activity.Zip(activity.Skip(1)).Any(x => x.First.End > x.Second.Start) ||
            windows.Sum(Seconds) != expectedPlannedSeconds)
            return null;
        var result = new List<LossInterval>();
        foreach (var window in windows)
        foreach (var interval in activity)
        {
            if (interval.End <= window.Start) continue;
            if (interval.Start >= window.End) break;
            result.Add(new(interval.Start > window.Start ? interval.Start : window.Start,
                interval.End < window.End ? interval.End : window.End));
        }
        return result.Sum(Seconds) == expectedLossSeconds ? result : null;
    }
}
