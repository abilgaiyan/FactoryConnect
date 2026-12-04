using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class AggregateOeeCalculatorTests
{
    [Fact]
    public void UnequalMachineVolumesUseAdditiveOperands()
    {
        var result = AggregateOeeCalculator.Calculate([
            new(50, 100, 40, 9, 10),
            new(900, 900, 450, 80, 100)]);
        Assert.Equal(0.95m, result.Availability);
        Assert.Equal(0.51578947m, result.Performance);
        Assert.Equal(0.80909091m, result.Quality);
        Assert.Equal(0.39645454m, result.Oee);
    }

    [Fact]
    public void MissingOccurrenceWithholdsAllMetrics()
    {
        Assert.Equal(new AggregateOeeResult(null, null, null, null),
            AggregateOeeCalculator.Calculate([new(50, 100, 40, 9, 10), null]));
        Assert.Equal(new AggregateOeeResult(null, null, null, null),
            AggregateOeeCalculator.Calculate([]));
    }

    [Fact]
    public void GenuineZeroQualityRemainsZero()
    {
        var result = AggregateOeeCalculator.Calculate([new(50, 100, 40, 0, 10)]);
        Assert.Equal(0m, result.Quality);
        Assert.Equal(0m, result.Oee);
    }

    [Fact]
    public void InvalidEvidenceAndZeroDenominatorsAreNotInvented()
    {
        Assert.Null(AggregateOeeCalculator.Calculate([new(101, 100, 40, 9, 10)]).Oee);
        var result = AggregateOeeCalculator.Calculate([new(0, 100, 0, 0, 0)]);
        Assert.Equal(0m, result.Availability);
        Assert.Null(result.Performance);
        Assert.Null(result.Quality);
        Assert.Null(result.Oee);
    }
}
