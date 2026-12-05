using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class ApprovedDowntimeActivityQualifierTests
{
    [Fact]
    public void RequiresExactDurableStoppedActivityAndFrontier()
    {
        var machine = Guid.NewGuid();
        var processor = new ObservationProcessorId("machine-state-activity");
        var stream = new ObservationStreamId(new MachineId(machine),"execution");
        var start = new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero);
        var end = start.AddMinutes(5);
        var period = new DurableMachineActivityPeriod(processor,new ObservationPosition(12),stream,
            1,12,new MachineActivityPeriod(new MachineId(machine),MachineState.Stopped,start,end));
        var candidate = new ApprovedDowntimeCandidate(Guid.NewGuid(),Guid.NewGuid(),machine,
            processor.Value,12,start,end,"setup");
        Assert.Single(ApprovedDowntimeActivityQualifier.Qualify(machine,stream,processor,new(12),[period],[candidate])!);
        Assert.Null(ApprovedDowntimeActivityQualifier.Qualify(machine,stream,processor,new(11),[period],[candidate]));
        Assert.Null(ApprovedDowntimeActivityQualifier.Qualify(machine,stream,processor,new(12),[period],[candidate with { EndsAtUtc = end.AddSeconds(1) }]));
        Assert.Null(ApprovedDowntimeActivityQualifier.Qualify(machine,stream,processor,new(12),[],[candidate]));
        Assert.Null(ApprovedDowntimeActivityQualifier.Qualify(machine,stream,processor,new(12),[period],[candidate,candidate]));
    }
}
