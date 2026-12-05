namespace FactoryConnect.Core.Metrics;

public sealed record QualityQuantityOperands(decimal GoodQuantity, decimal TotalQuantity);
public sealed record QualityRejectionResult(decimal? TotalQuantity, decimal? GoodQuantity,
    decimal? RejectedQuantity, decimal? Quality, decimal? RejectionRate);

public static class QualityRejectionCalculator
{
    public static QualityRejectionResult Calculate(IReadOnlyList<QualityQuantityOperands?> occurrences)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        if (occurrences.Count == 0 || occurrences.Any(x => x is null ||
            x.GoodQuantity < 0 || x.TotalQuantity < x.GoodQuantity))
            return new(null, null, null, null, null);
        var total = occurrences.Sum(x => x!.TotalQuantity);
        var good = occurrences.Sum(x => x!.GoodQuantity);
        var rejected = total - good;
        return new(total, good, rejected,
            total == 0 ? null : Math.Round(good / total, 8, MidpointRounding.ToEven),
            total == 0 ? null : Math.Round(rejected / total, 8, MidpointRounding.ToEven));
    }
}
