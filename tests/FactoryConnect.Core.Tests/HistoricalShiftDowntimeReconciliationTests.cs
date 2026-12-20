using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class HistoricalShiftDowntimeReconciliationTests
{
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public void ExactHistoricalEvidenceRequired(bool wrongSequence,bool missingFact)
    {
        var machine = MachineId.New();
        var site = new SiteId("site");
        var company = new CompanyId("company");
        var line = new ProductionLineId("line");
        var assignment = new ShiftScheduleAssignmentId("assignment");
        var shiftId = new ShiftId("shift");
        var start = new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero);
        var end = start.AddHours(1);
        var shift = new ShiftOccurrenceId(site,assignment,shiftId,start,end);
        var day = new ProductionDayId(site,new DateOnly(2026,12,1));
        var stream = new ObservationStreamId(machine,"execution");
        var processor = new ObservationProcessorId("machine-state-activity");
        var metricStream = MetricInputStreamId.ForMachine(machine);
        var revision = new MetricAggregationCheckpoint(new MetricAggregationProcessorId("aggregation"),metricStream,new(2));
        var context = new ContextualizedActivityInterval
        {
            Id = new("context"), SourceProcessorId = processor, SourcePosition = new(12),
            SourceStreamId = stream, SourceInstanceId = 1, SourceSequence = wrongSequence ? 13UL : 12UL,
            CompanyId = company, SiteId = site, ProductionLineId = line, MachineId = machine,
            State = MachineState.Stopped, StartsAtUtc = start, EndsAtUtc = end,
            ShiftId = shiftId, ShiftScheduleAssignmentId = assignment
        };
        PositionedMetricInputFact Input(ulong position,string key) => new(metricStream,new(position),new DurableMetricInputFact
        {
            Id = new("fact-"+position), Key = key, Value = 3600m, Unit = MetricInputFactUnits.Seconds,
            StartsAtUtc = start, EndsAtUtc = end, CompanyId = company, SiteId = site,
            ProductionLineId = line, MachineId = machine, ShiftId = shiftId,
            ShiftScheduleAssignmentId = assignment, IsPlannedProductionTime = true,
            PlannedProductionScheduleAssignmentId = new("plan"),
            SourceContextualizedActivityIntervalId = context.Id, SourceEligibilityIntervalId = new ProductionTimeEligibilityIntervalId("eligibility")
        },shift,day);
        PositionedMetricInputFact[] facts = missingFact
            ? [Input(1,MetricInputFactKeys.PlannedProductionDuration)]
            : [Input(1,MetricInputFactKeys.PlannedProductionDuration),Input(2,MetricInputFactKeys.StoppedDuration)];
        var activity = new DurableMachineActivityPeriod(processor,new(12),stream,1,12,
            new MachineActivityPeriod(machine,MachineState.Stopped,start,end));
        var approval = new ApprovedDowntimeCandidate(Guid.NewGuid(),Guid.NewGuid(),machine.Value,
            processor.Value,12,start,end,"setup");
        var result = HistoricalShiftDowntimeReconciliation.Calculate(revision,shift,new(3600,0),
            stream,processor,new(12),facts,[context],[activity],[approval]);
        if (wrongSequence || missingFact) { Assert.Null(result); return; }
        Assert.NotNull(result);
        var reason = Assert.Single(result.Classified);
        Assert.Equal("setup",reason.ReasonCode);
        Assert.Equal(3600m,reason.Seconds);
        Assert.Equal(0m,result.UnclassifiedSeconds);
        Assert.Null(HistoricalShiftDowntimeReconciliation.Calculate(revision,shift,new(3600,0),
            stream,processor,new(12),facts,[context,context with { Id = new("unused") }],[activity],[approval]));
        Assert.Null(HistoricalShiftDowntimeReconciliation.Calculate(revision,shift,new(3600,0),
            stream,processor,new(12),facts,[context],[activity,activity],[approval]));
        Assert.Null(HistoricalShiftDowntimeReconciliation.Calculate(revision,shift,new(3600,0),
            stream,processor,new(12),facts,[context with { SourceInstanceId = 2 }],[activity],[approval]));
        var unclassified = HistoricalShiftDowntimeReconciliation.Calculate(revision,shift,new(3600,0),
            stream,processor,new(12),facts,[context],[activity],[]);
        Assert.NotNull(unclassified);
        Assert.Empty(unclassified.Classified);
        Assert.Equal(3600m,unclassified.UnclassifiedSeconds);

        // Unrelated valid activity must not change historical reconciliation.
        var unrelated = new DurableMachineActivityPeriod(
            processor,new(11),stream,1,11,
            new MachineActivityPeriod(
                machine,MachineState.Idle,start.AddHours(-1),start));

        var authoritativeApproved =
            HistoricalShiftDowntimeReconciliation.Calculate(
                revision,shift,new(3600,0),stream,processor,new(12),
                facts,[context],[unrelated,activity],[approval]);

        var targetedApproved =
            HistoricalShiftDowntimeReconciliation.Calculate(
                revision,shift,new(3600,0),stream,processor,new(12),
                facts,[context],[activity],[approval]);

        Assert.NotNull(authoritativeApproved);
        Assert.NotNull(targetedApproved);

        Assert.Equal(
            authoritativeApproved.Classified.ToArray(),
            targetedApproved.Classified.ToArray());

        Assert.Equal(
            authoritativeApproved.UnclassifiedSeconds,
            targetedApproved.UnclassifiedSeconds);

        var authoritativeUnclassified =
            HistoricalShiftDowntimeReconciliation.Calculate(
                revision,shift,new(3600,0),stream,processor,new(12),
                facts,[context],[unrelated,activity],[]);

        var targetedUnclassified =
            HistoricalShiftDowntimeReconciliation.Calculate(
                revision,shift,new(3600,0),stream,processor,new(12),
                facts,[context],[activity],[]);

        Assert.NotNull(authoritativeUnclassified);
        Assert.NotNull(targetedUnclassified);

        Assert.Equal(
            authoritativeUnclassified.Classified.ToArray(),
            targetedUnclassified.Classified.ToArray());

        Assert.Equal(
            authoritativeUnclassified.UnclassifiedSeconds,
            targetedUnclassified.UnclassifiedSeconds);

        // Unrelated activity cannot substitute for missing required evidence.
        Assert.Null(HistoricalShiftDowntimeReconciliation.Calculate(
            revision,shift,new(3600,0),stream,processor,new(12),
            facts,[context],[unrelated],[approval]));

        Assert.Null(HistoricalShiftDowntimeReconciliation.Calculate(
            revision,shift,new(3600,0),stream,processor,new(12),
            facts,[context],[],[]));

        // Selected activity must remain within the qualified frontier.
        Assert.Null(HistoricalShiftDowntimeReconciliation.Calculate(
            revision,shift,new(3600,0),stream,processor,new(11),
            facts,[context],[activity],[approval]));

        // Original activity identity and temporal coverage remain mandatory.
        var wrongSequenceActivity = new DurableMachineActivityPeriod(
            processor,new(12),stream,1,99,
            new MachineActivityPeriod(
                machine,MachineState.Stopped,start,end));

        Assert.Null(HistoricalShiftDowntimeReconciliation.Calculate(
            revision,shift,new(3600,0),stream,processor,new(12),
            facts,[context],[wrongSequenceActivity],[approval]));

        var outsideShiftActivity = new DurableMachineActivityPeriod(
            processor,new(12),stream,1,12,
            new MachineActivityPeriod(
                machine,MachineState.Stopped,
                start.AddHours(-1),start));

        Assert.Null(HistoricalShiftDowntimeReconciliation.Calculate(
            revision,shift,new(3600,0),stream,processor,new(12),
            facts,[context],[outsideShiftActivity],[approval]));

    }
}
