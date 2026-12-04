namespace FactoryConnect.Core.Metrics;

/// <summary>One already-qualified, non-overlapping machine occurrence.
/// Callers must establish roster coverage and revision coherence before supplying operands.</summary>
public sealed record AggregateOeeOperands(
    decimal ActualProductionTime,
    decimal PlannedOperatingTime,
    decimal IdealProductionDuration,
    decimal GoodQuantity,
    decimal TotalQuantity);

public sealed record AggregateOeeResult(
    decimal? Availability, decimal? Performance, decimal? Quality, decimal? Oee);

public static class AggregateOeeCalculator
{
    /// <summary>Null entries represent missing expected occurrences, never zero production.</summary>
    public static AggregateOeeResult Calculate(IReadOnlyList<AggregateOeeOperands?> occurrences)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        if (occurrences.Count == 0 || occurrences.Any(x => x is null ||
            x.ActualProductionTime < 0 || x.PlannedOperatingTime < x.ActualProductionTime ||
            x.IdealProductionDuration < 0 || x.GoodQuantity < 0 || x.TotalQuantity < x.GoodQuantity))
            return new(null, null, null, null);

        var actual = occurrences.Sum(x => x!.ActualProductionTime);
        var planned = occurrences.Sum(x => x!.PlannedOperatingTime);
        var ideal = occurrences.Sum(x => x!.IdealProductionDuration);
        var good = occurrences.Sum(x => x!.GoodQuantity);
        var total = occurrences.Sum(x => x!.TotalQuantity);
        decimal? availability = planned > 0 ? Round(actual / planned) : null;
        decimal? performance = actual > 0 ? Round(ideal / actual) : null;
        decimal? quality = total > 0 ? Round(good / total) : null;
        var product = availability * performance * quality;
        return new(availability, performance, quality,
            product is >= 0 and <= 1 ? Round(product.Value) : null);
    }

    private static decimal Round(decimal value) => Math.Round(value, 8, MidpointRounding.ToEven);
}
