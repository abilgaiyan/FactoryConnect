using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public static class DowntimeOriginalActivityVerifier
{
    public static bool Verify(IReadOnlyList<PositionedMetricInputFact> facts,
        IReadOnlyList<ContextualizedActivityInterval> contexts,
        IReadOnlyList<DurableMachineActivityPeriod> activity)
    {
        if (!DowntimeOriginalActivityMatcher.Matches(facts,contexts,activity)) return false;
        if (contexts.Select(x => x.Id).Distinct().Count() != contexts.Count ||
            activity.Select(x => (x.StreamId,x.ProcessorId,x.Position)).Distinct().Count() != activity.Count)
            return false;
        var byContext = contexts.ToDictionary(x => x.Id);
        var byActivity = activity.ToDictionary(x => (x.StreamId,x.ProcessorId,x.Position));
        foreach (var input in facts)
        {
            var fact = input.Fact;
            if (fact.SourceContextualizedActivityIntervalId is not { } id ||
                !byContext.TryGetValue(id,out var context) ||
                !byActivity.TryGetValue((context.SourceStreamId,context.SourceProcessorId,context.SourcePosition),out var source))
                return false;
            if (context.MachineId != fact.MachineId || context.SiteId != fact.SiteId ||
                context.CompanyId != fact.CompanyId || context.ProductionLineId != fact.ProductionLineId ||
                context.ShiftId != fact.ShiftId || context.ShiftScheduleAssignmentId != fact.ShiftScheduleAssignmentId ||
                context.ProductionContextAssignmentId != fact.ProductionContextAssignmentId ||
                context.ProductionOrderId != fact.ProductionOrderId || context.OperationId != fact.OperationId ||
                context.PartId != fact.PartId || context.OperatorId != fact.OperatorId ||
                fact.StartsAtUtc < context.StartsAtUtc || fact.EndsAtUtc > context.EndsAtUtc ||
                source.InstanceId != context.SourceInstanceId || source.Sequence != context.SourceSequence ||
                source.Period.MachineId != context.MachineId || source.Period.State != context.State ||
                context.StartsAtUtc < source.Period.StartedAt || context.EndsAtUtc > source.Period.EndedAt)
                return false;
            var expected = context.State switch
            {
                MachineState.Running => MetricInputFactKeys.RunningDuration,
                MachineState.Idle => MetricInputFactKeys.IdleDuration,
                MachineState.Stopped => MetricInputFactKeys.StoppedDuration,
                MachineState.Fault => MetricInputFactKeys.AlarmDuration,
                MachineState.Offline => MetricInputFactKeys.OfflineDuration,
                _ => null
            };
            if (expected is null || (fact.Key != MetricInputFactKeys.PlannedProductionDuration &&
                fact.Key != expected)) return false;
        }
        return true;
    }
}
