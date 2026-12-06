using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public static class DowntimeOriginalActivityMatcher
{
    public static bool Matches(IReadOnlyList<PositionedMetricInputFact> facts,
        IReadOnlyList<ContextualizedActivityInterval> contexts,
        IReadOnlyList<DurableMachineActivityPeriod> activity)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(activity);
        if (contexts.Select(x => x.Id).Distinct().Count() != contexts.Count ||
            activity.Select(x => (x.StreamId,x.ProcessorId,x.Position)).Distinct().Count() != activity.Count)
            return false;
        var byContext = contexts.ToDictionary(x => x.Id);
        var byActivity = activity.ToDictionary(x => (x.StreamId,x.ProcessorId,x.Position));
        var used = new HashSet<ContextualizedActivityIntervalId>();
        foreach (var input in facts)
        {
            var fact = input.Fact;
            if (fact.SourceContextualizedActivityIntervalId is not { } id ||
                !byContext.TryGetValue(id,out var context) ||
                !byActivity.TryGetValue((context.SourceStreamId,context.SourceProcessorId,context.SourcePosition),out var original))
                return false;
            if (original.InstanceId != context.SourceInstanceId || original.Sequence != context.SourceSequence ||
                original.Period.MachineId != context.MachineId || original.Period.State != context.State ||
                fact.MachineId != context.MachineId ||
                context.StartsAtUtc < original.Period.StartedAt || context.EndsAtUtc > original.Period.EndedAt ||
                context.EndsAtUtc <= context.StartsAtUtc ||
                fact.StartsAtUtc < context.StartsAtUtc || fact.EndsAtUtc > context.EndsAtUtc ||
                fact.EndsAtUtc <= fact.StartsAtUtc)
                return false;
            if (fact.Key != MetricInputFactKeys.PlannedProductionDuration)
            {
                var expected = context.State switch
                {
                    MachineState.Running => MetricInputFactKeys.RunningDuration,
                    MachineState.Idle => MetricInputFactKeys.IdleDuration,
                    MachineState.Stopped => MetricInputFactKeys.StoppedDuration,
                    MachineState.Fault => MetricInputFactKeys.AlarmDuration,
                    MachineState.Offline => MetricInputFactKeys.OfflineDuration,
                    _ => null
                };
                if (expected is null || fact.Key != expected) return false;
            }
            used.Add(id);
        }
        return used.Count == contexts.Count;
    }
}
