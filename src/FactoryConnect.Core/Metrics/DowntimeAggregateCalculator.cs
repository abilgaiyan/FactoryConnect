namespace FactoryConnect.Core.Metrics;

public static class DowntimeAggregateCalculator
{
    public static DowntimeReconciliationResult? Calculate(IReadOnlyList<DowntimeReconciliationResult?> rows)
    {
        if (rows.Count == 0 || rows.Any(x => x is null || x.UnclassifiedSeconds < 0 ||
            x.Classified.Any(y => string.IsNullOrWhiteSpace(y.ReasonCode) || y.Seconds < 0) ||
            x.Classified.Select(y => y.ReasonCode).Distinct(StringComparer.Ordinal).Count() != x.Classified.Count))
            return null;
        return new(rows.SelectMany(x => x!.Classified)
            .GroupBy(x => x.ReasonCode,StringComparer.Ordinal)
            .Select(g => new ClassifiedLoss(g.Key,g.Sum(x => x.Seconds)))
            .OrderByDescending(x => x.Seconds).ThenBy(x => x.ReasonCode,StringComparer.Ordinal).ToArray(),
            rows.Sum(x => x!.UnclassifiedSeconds));
    }
}
