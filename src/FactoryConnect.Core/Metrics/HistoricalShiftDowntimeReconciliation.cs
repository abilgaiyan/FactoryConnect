using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Reconciles a caller-supplied authoritative historical evidence cut.
/// Approval is attributed only to loss facts derived from the exact approved activity position.</summary>
public static class HistoricalShiftDowntimeReconciliation
{
    public static DowntimeReconciliationResult? Calculate(
        MetricAggregationCheckpoint revision, ShiftOccurrenceId shift,
        AvailabilityLossOperands published, ObservationStreamId stream,
        ObservationProcessorId processor, ObservationPosition frontier,
        IReadOnlyList<PositionedMetricInputFact> facts,
        IReadOnlyList<ContextualizedActivityInterval> contexts,
        IReadOnlyList<DurableMachineActivityPeriod> activity,
        IReadOnlyList<ApprovedDowntimeCandidate> approved)
    {
        if (revision.StreamId.MachineId != stream.MachineId) return null;
        var losses = DowntimeDurationFactQualifier.Qualify(facts,revision,shift,published);
        if (losses is null || !DowntimeOriginalActivityVerifier.Verify(facts,contexts,activity))
            return null;
        var stops = ApprovedDowntimeActivityQualifier.Qualify(stream.MachineId.Value,
            stream,processor,frontier,activity,approved);
        if (stops is null) return null;
        var byContext = contexts.ToDictionary(x => x.Id);
        var byPosition = approved.ToDictionary(x => (ulong)x.ObservationPosition);
        var matched = new List<ApprovedStopInterval>();
        foreach (var input in facts.Where(x => x.Fact.Key is MetricInputFactKeys.StoppedDuration or
            MetricInputFactKeys.AlarmDuration or MetricInputFactKeys.OfflineDuration))
        {
            var fact = input.Fact;
            var context = byContext[fact.SourceContextualizedActivityIntervalId!.Value];
            if (context.SourceStreamId != stream || context.SourceProcessorId != processor)
                return null;
            if (byPosition.TryGetValue(context.SourcePosition.Value,out var candidate))
                matched.Add(new(fact.StartsAtUtc,fact.EndsAtUtc,candidate.ReasonCode));
        }
        return DowntimeReconciliation.Calculate(losses,matched,
            published.PlannedSeconds-published.RunningSeconds);
    }
}
