using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class DowntimeCalendarIntersectionTests
{
    private static DateTimeOffset At(int minute) =>
        new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero).AddMinutes(minute);
    private static PlannedProductionInterval Window(int start,int end) => new()
    {
        SourceAssignmentId = new PlannedProductionScheduleAssignmentId("plan"),
        CompanyId = new CompanyId("company"),
        SiteId = new SiteId("site"),
        ProductionLineId = new ProductionLineId("line"),
        FactoryDate = new DateOnly(2026,12,1),
        StartsAtUtc = At(start), EndsAtUtc = At(end),
    };

    [Fact]
    public void ClipsAtShiftAndExcludesBreak()
    {
        var result = DowntimeCalendarIntersection.Calculate(At(0),At(60),
            [Window(-10,20),Window(30,70)],[new(At(-5),At(40))],3000,1800);
        Assert.NotNull(result);
        Assert.Equal(new LossInterval(At(0),At(20)),result[0]);
        Assert.Equal(new LossInterval(At(30),At(40)),result[1]);
        Assert.Equal(2,result.Count);
    }

    [Fact]
    public void RejectsOverlapAndDurationMismatch()
    {
        Assert.Null(DowntimeCalendarIntersection.Calculate(At(0),At(60),
            [Window(0,60)],[new(At(0),At(20))],3600,1000));
        Assert.Null(DowntimeCalendarIntersection.Calculate(At(0),At(60),
            [Window(0,40),Window(30,60)],[],4200,0));
        Assert.Null(DowntimeCalendarIntersection.Calculate(At(0),At(60),
            [Window(0,60)],[],3500,0));
    }

    [Fact]
    public void ZeroPlannedAndLossCanBeExplicitlyQualified()
    {
        Assert.Empty(DowntimeCalendarIntersection.Calculate(At(0),At(60),[],[],0,0)!);
    }
}
