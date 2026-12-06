using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class DowntimeShiftCoverageTests
{
    [Fact]
    public void RequiresKnownNonOverlappingCoverageOnlyInsidePlannedWindows()
    {
        var machine = MachineId.New();
        var stream = new ObservationStreamId(machine,"execution");
        var processor = new ObservationProcessorId("activity");
        var start = new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero);
        DateTimeOffset At(int m) => start.AddMinutes(m);
        PlannedProductionInterval Window(int a,int b) => new()
        {
            SourceAssignmentId = new PlannedProductionScheduleAssignmentId("plan"),
            CompanyId = new CompanyId("company"), SiteId = new SiteId("site"),
            ProductionLineId = new ProductionLineId("line"), FactoryDate = new DateOnly(2026,12,1),
            StartsAtUtc = At(a), EndsAtUtc = At(b)
        };
        DurableMachineActivityPeriod Period(ulong position,int a,int b,MachineState state) =>
            new(processor,new ObservationPosition(position),stream,1,position,
                new MachineActivityPeriod(machine,state,At(a),At(b)));
        var windows = new[] { Window(0,20),Window(30,60) };
        var first = Period(1,0,20,MachineState.Running);
        var second = Period(2,30,60,MachineState.Stopped);
        Assert.True(DowntimeShiftCoverage.IsComplete(At(0),At(60),windows,[first,second]));
        Assert.False(DowntimeShiftCoverage.IsComplete(At(0),At(60),windows,[first]));
        Assert.False(DowntimeShiftCoverage.IsComplete(At(0),At(60),windows,[first,second,Period(3,35,40,MachineState.Running)]));
        Assert.False(DowntimeShiftCoverage.IsComplete(At(0),At(60),windows,[first,Period(2,30,60,MachineState.Unknown)]));
    }
}
