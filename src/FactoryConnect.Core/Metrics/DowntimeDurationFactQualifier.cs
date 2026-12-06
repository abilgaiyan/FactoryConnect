using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Validates planned duration and state facts sharing exact eligibility lineage.
/// Does not independently establish the original observation identity.</summary>
public static class DowntimeDurationFactQualifier
{
    public static IReadOnlyList<LossInterval>? Qualify(
        IReadOnlyList<PositionedMetricInputFact> inputs, MetricAggregationCheckpoint revision,
        ShiftOccurrenceId shift, AvailabilityLossOperands published)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(published);
        if (published.RunningSeconds < 0 || published.PlannedSeconds < published.RunningSeconds ||
            inputs.Any(x => x.StreamId != revision.StreamId || x.Position > revision.Position ||
                x.ShiftOccurrenceId != shift || x.Fact.IsPlannedProductionTime != true ||
                x.Fact.SourceEligibilityIntervalId is null ||
                x.Fact.SourceContextualizedActivityIntervalId is null ||
                x.Fact.Unit != MetricInputFactUnits.Seconds ||
                x.Fact.StartsAtUtc < shift.StartsAtUtc || x.Fact.EndsAtUtc > shift.EndsAtUtc ||
                x.Fact.EndsAtUtc <= x.Fact.StartsAtUtc ||
                x.Fact.Value != (decimal)(x.Fact.EndsAtUtc-x.Fact.StartsAtUtc).TotalSeconds) ||
            inputs.Select(x => x.Position).Distinct().Count() != inputs.Count)
            return null;
        var windows = new List<LossInterval>();
        var losses = new List<LossInterval>();
        decimal planned = 0, running = 0;
        foreach (var group in inputs.GroupBy(x => x.Fact.SourceEligibilityIntervalId))
        {
            var facts = group.Select(x => x.Fact).ToArray();
            if (facts.Length != 2) return null;
            var plans = facts.Where(x => x.Key == MetricInputFactKeys.PlannedProductionDuration).ToArray();
            if (plans.Length != 1) return null;
            var plan = plans[0];
            var state = facts.Single(x => x.Key != MetricInputFactKeys.PlannedProductionDuration);
            if (state.SourceContextualizedActivityIntervalId != plan.SourceContextualizedActivityIntervalId ||
                state.StartsAtUtc != plan.StartsAtUtc || state.EndsAtUtc != plan.EndsAtUtc ||
                state.PlannedProductionScheduleAssignmentId != plan.PlannedProductionScheduleAssignmentId ||
                state.ProductionLineId != plan.ProductionLineId ||
                state.CompanyId != plan.CompanyId || state.SiteId != plan.SiteId ||
                state.MachineId != plan.MachineId || state.Value != plan.Value)
                return null;
            var interval = new LossInterval(plan.StartsAtUtc,plan.EndsAtUtc);
            windows.Add(interval);
            planned += plan.Value;
            if (state.Key == MetricInputFactKeys.RunningDuration) running += state.Value;
            else if (state.Key is MetricInputFactKeys.IdleDuration or MetricInputFactKeys.StoppedDuration or
                MetricInputFactKeys.AlarmDuration or MetricInputFactKeys.OfflineDuration) losses.Add(interval);
            else return null;
        }
        var ordered = windows.OrderBy(x => x.Start).ToArray();
        if (ordered.Zip(ordered.Skip(1)).Any(x => x.First.End > x.Second.Start) ||
            planned != published.PlannedSeconds || running != published.RunningSeconds)
            return null;
        return losses.OrderBy(x => x.Start).ToArray();
    }
}
