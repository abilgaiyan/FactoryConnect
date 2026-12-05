using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class DowntimeReconciliationTests
{
    private static DateTimeOffset At(int minute) =>
        new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero).AddMinutes(minute);

    [Fact]
    public void ClipsApprovedStopToPlannedLossExcludingBreakAndRetainsUnclassified()
    {
        var result = DowntimeReconciliation.Calculate(
            [new(At(0),At(20)),new(At(30),At(60))],
            [new(At(10),At(40),"setup")],3000);
        Assert.NotNull(result);
        Assert.Equal(1200m,Assert.Single(result.Classified).Seconds);
        Assert.Equal(1800m,result.UnclassifiedSeconds);
    }

    [Fact]
    public void RejectsOverlappingExplanationsAndMismatchedLoss()
    {
        Assert.Null(DowntimeReconciliation.Calculate([new(At(0),At(60))],
            [new(At(0),At(30),"a"),new(At(20),At(40),"b")],3600));
        Assert.Null(DowntimeReconciliation.Calculate([new(At(0),At(60))],[],3500));
        Assert.Null(DowntimeReconciliation.Calculate([new(At(0),At(40)),new(At(30),At(60))],[],4200));
    }

    [Fact]
    public void MissingExplanationsRemainUnclassified()
    {
        var result = DowntimeReconciliation.Calculate([new(At(0),At(60))],[],3600);
        Assert.NotNull(result);
        Assert.Empty(result.Classified);
        Assert.Equal(3600m,result.UnclassifiedSeconds);
    }
}
