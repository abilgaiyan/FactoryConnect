using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class ShiftDowntimeReconciliationTests
{
    [Fact]
    public void ReconcilesApprovedStopAndIdleAcrossBreak()
    {
        var machine = Guid.NewGuid();
        var processor = new ObservationProcessorId("machine-state-activity");
        var stream = new ObservationStreamId(new MachineId(machine),"execution");
        var start = new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero);
        DateTimeOffset At(int minute) => start.AddMinutes(minute);
        PlannedProductionInterval Window(int a,int b) => new()
        {
            SourceAssignmentId = new PlannedProductionScheduleAssignmentId("plan"),
            CompanyId = new CompanyId("company"), SiteId = new SiteId("site"),
            ProductionLineId = new ProductionLineId("line"), FactoryDate = new DateOnly(2026,12,1),
            StartsAtUtc = At(a), EndsAtUtc = At(b)
        };
        var stopped = new DurableMachineActivityPeriod(processor,new ObservationPosition(12),stream,
            1,12,new MachineActivityPeriod(new MachineId(machine),MachineState.Stopped,At(0),At(40)));
        var idle = new DurableMachineActivityPeriod(processor,new ObservationPosition(13),stream,
            1,13,new MachineActivityPeriod(new MachineId(machine),MachineState.Idle,At(40),At(60)));
        var candidate = new ApprovedDowntimeCandidate(Guid.NewGuid(),Guid.NewGuid(),machine,
            processor.Value,12,At(0),At(40),"setup");
        var result = ShiftDowntimeReconciliation.Calculate(machine,stream,processor,new(13),
            At(0),At(60),[Window(0,20),Window(30,60)],[stopped,idle],[candidate],new(3000,0));
        Assert.NotNull(result);
        Assert.Equal(1800m,Assert.Single(result.Classified).Seconds);
        Assert.Equal(1200m,result.UnclassifiedSeconds);
        Assert.Null(ShiftDowntimeReconciliation.Calculate(machine,stream,processor,new(13),
            At(0),At(60),[Window(0,20),Window(30,60)],[stopped],[candidate],new(3000,0)));
    }
}
