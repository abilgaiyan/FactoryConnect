namespace FactoryConnect.Core.Metrics;

public sealed record LossInterval(DateTimeOffset Start, DateTimeOffset End);
public sealed record ApprovedStopInterval(DateTimeOffset Start, DateTimeOffset End, string ReasonCode);
public sealed record ClassifiedLoss(string ReasonCode, decimal Seconds);
public sealed record DowntimeReconciliationResult(IReadOnlyList<ClassifiedLoss> Classified, decimal UnclassifiedSeconds);

/// <summary>Operates on one machine and shift, with already qualified planned non-running intervals
/// and independently approved, identity-verified stop explanations. Does not qualify source evidence.</summary>
public static class DowntimeReconciliation
{
    public static DowntimeReconciliationResult? Calculate(
        IReadOnlyList<LossInterval> loss, IReadOnlyList<ApprovedStopInterval> approved,
        decimal expectedLossSeconds)
    {
        ArgumentNullException.ThrowIfNull(loss);
        ArgumentNullException.ThrowIfNull(approved);
        static bool Valid(DateTimeOffset start, DateTimeOffset end) =>
            start.Offset == TimeSpan.Zero && end.Offset == TimeSpan.Zero && start < end;
        static decimal Seconds(DateTimeOffset start, DateTimeOffset end) =>
            (decimal)(end - start).Ticks / TimeSpan.TicksPerSecond;
        if (expectedLossSeconds < 0 || loss.Any(x => !Valid(x.Start,x.End)) ||
            approved.Any(x => !Valid(x.Start,x.End) || string.IsNullOrWhiteSpace(x.ReasonCode)))
            return null;
        var windows = loss.OrderBy(x => x.Start).ToArray();
        var stops = approved.OrderBy(x => x.Start).ToArray();
        if (windows.Zip(windows.Skip(1)).Any(x => x.First.End > x.Second.Start) ||
            stops.Zip(stops.Skip(1)).Any(x => x.First.End > x.Second.Start) ||
            windows.Sum(x => Seconds(x.Start,x.End)) != expectedLossSeconds)
            return null;
        var totals = new Dictionary<string,decimal>(StringComparer.Ordinal);
        foreach (var window in windows)
        foreach (var stop in stops)
        {
            if (stop.End <= window.Start) continue;
            if (stop.Start >= window.End) break;
            var start = stop.Start > window.Start ? stop.Start : window.Start;
            var end = stop.End < window.End ? stop.End : window.End;
            totals[stop.ReasonCode] = totals.GetValueOrDefault(stop.ReasonCode) + Seconds(start,end);
        }
        return new(totals.OrderByDescending(x => x.Value).ThenBy(x => x.Key,StringComparer.Ordinal)
            .Select(x => new ClassifiedLoss(x.Key,x.Value)).ToArray(),
            expectedLossSeconds - totals.Values.Sum());
    }
}
