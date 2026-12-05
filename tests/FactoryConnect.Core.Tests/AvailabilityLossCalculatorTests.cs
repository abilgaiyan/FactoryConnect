using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class AvailabilityLossCalculatorTests
{
    [Fact]
    public void AggregatesDurationsNotAveragePercentages()
    {
        var result = AvailabilityLossCalculator.Calculate([new(3600,1800),new(10800,10800)]);
        Assert.Equal(14400m,result.PlannedSeconds);
        Assert.Equal(12600m,result.RunningSeconds);
        Assert.Equal(1800m,result.NonRunningPlannedSeconds);
        Assert.Equal(0.125m,result.LossRatio);
    }

    [Fact]
    public void ZeroPlannedTimeHasNoRatio()
    {
        var result = AvailabilityLossCalculator.Calculate([new(0,0)]);
        Assert.Equal(0m,result.NonRunningPlannedSeconds);
        Assert.Null(result.LossRatio);
    }

    [Fact]
    public void MissingOrInvalidEvidenceWithholdsLoss()
    {
        Assert.Null(AvailabilityLossCalculator.Calculate([new(100,90),null]).NonRunningPlannedSeconds);
        Assert.Null(AvailabilityLossCalculator.Calculate([new(100,101)]).NonRunningPlannedSeconds);
        Assert.Null(AvailabilityLossCalculator.Calculate([new(100,-1)]).NonRunningPlannedSeconds);
        Assert.Null(AvailabilityLossCalculator.Calculate([]).NonRunningPlannedSeconds);
    }
}
