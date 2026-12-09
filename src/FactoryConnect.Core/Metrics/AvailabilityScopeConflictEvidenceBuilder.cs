using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Uses the very same historical contribution set as the snapshot aggregates.</summary>
public static class AvailabilityScopeConflictEvidenceBuilder
{
    public static async Task<OperationalMetricComponentSnapshot> BuildSnapshotAsync(
        OperationalMetricComponentSnapshotRequest request,
        MetricAggregationCheckpoint revision,
        IReadOnlyList<PositionedMetricInputFact> committedContributions,
        Func<MetricAggregateContributionSet, Task<IReadOnlyList<OperationalMetricComponent>>> buildComponents)
    {
        ArgumentNullException.ThrowIfNull(buildComponents);
        var validated = MetricInputContributionAggregator.Aggregate(revision.StreamId, committedContributions);
        var components = await buildComponents(validated);
        return new OperationalMetricComponentSnapshot(request.EvaluationKey, revision, components,
            BuildCore(request, revision, committedContributions, components, validated));
    }

    // The caller must have validated the entire committed cut in position order.
    // Only the requested period's detailed contributions need to remain resident.
    public static async Task<OperationalMetricComponentSnapshot> BuildFromValidatedCutAsync(
        OperationalMetricComponentSnapshotRequest request,
        MetricAggregationCheckpoint revision,
        IReadOnlyList<PositionedMetricInputFact> periodContributions,
        MetricAggregateContributionSet validated,
        Func<MetricAggregateContributionSet, Task<IReadOnlyList<OperationalMetricComponent>>> buildComponents)
    {
        ArgumentNullException.ThrowIfNull(validated);
        ArgumentNullException.ThrowIfNull(buildComponents);
        var components = await buildComponents(validated);
        return new OperationalMetricComponentSnapshot(request.EvaluationKey, revision, components,
            BuildCore(request, revision, periodContributions, components, validated));
    }

    public static AvailabilityScopeConflictEvidenceV1? Build(
        OperationalMetricComponentSnapshotRequest request,
        MetricAggregationCheckpoint revision,
        IReadOnlyList<PositionedMetricInputFact> committedContributions,
        IReadOnlyList<OperationalMetricComponent> components) =>
        BuildCore(request, revision, committedContributions, components, null);

    private static AvailabilityScopeConflictEvidenceV1? BuildCore(
        OperationalMetricComponentSnapshotRequest request,
        MetricAggregationCheckpoint revision,
        IReadOnlyList<PositionedMetricInputFact> committedContributions,
        IReadOnlyList<OperationalMetricComponent> components,
        MetricAggregateContributionSet? prevalidated)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(committedContributions);
        ArgumentNullException.ThrowIfNull(components);
        if (!request.IncludeAvailabilityScopeConflictEvidence)
        {
            return null;
        }

        if (revision.ProcessorId != request.ProcessorId || revision.StreamId.MachineId != request.EvaluationKey.MachineId ||
            committedContributions.Any(input => input.StreamId != revision.StreamId || input.Position.Value == 0 || input.Position > revision.Position))
        {
            throw new InvalidDataException("Conflict evidence requires the exact committed processor/stream cut.");
        }

        // Validate duplicate identities/positions, even outside this period.
        var validated = prevalidated ?? MetricInputContributionAggregator.Aggregate(revision.StreamId, committedContributions);
        var selected = committedContributions.Where(input => request.EvaluationKey.PeriodId switch
        {
            OperationalMetricPeriodId.Shift shift => input.ShiftOccurrenceId == shift.ShiftOccurrenceId,
            OperationalMetricPeriodId.ProductionDay day => input.ProductionDayId == day.ProductionDayId,
            _ => throw new InvalidDataException("Unsupported conflict evidence period."),
        });
        var numerator = components.SingleOrDefault(component => component.SourceIdentity.ComponentKey == MetricInputFactKeys.RunningDuration);
        var denominator = components.SingleOrDefault(component => component.SourceIdentity.ComponentKey == MetricInputFactKeys.PlannedProductionDuration);
        // Legacy component keys are not the declared eligibility-v1 contract.
        if (numerator is null || denominator is null)
        {
            return null;
        }

        ValidateAggregate(numerator, MetricInputFactKeys.RunningDuration);
        ValidateAggregate(denominator, MetricInputFactKeys.PlannedProductionDuration);
        PositionedMetricInputFact? offending = null;
        foreach (var input in selected.Where(input => input.Fact.Key == MetricInputFactKeys.RunningDuration ||
                     input.Fact.Key == MetricInputFactKeys.PlannedProductionDuration))
        {
            var fact = input.Fact;
            if (fact.Unit != MetricInputFactUnits.Seconds || fact.EndsAtUtc <= fact.StartsAtUtc ||
                fact.StartsAtUtc.Offset != TimeSpan.Zero || fact.EndsAtUtc.Offset != TimeSpan.Zero ||
                fact.Value <= 0 || fact.Value != (decimal)(fact.EndsAtUtc - fact.StartsAtUtc).Ticks / TimeSpan.TicksPerSecond ||
                fact.SourceEligibilityIntervalId is null or { IsEmpty: true } || fact.SourceContextualizedActivityIntervalId is null or { IsEmpty: true } ||
                fact.IsPlannedProductionTime is null ||
                (fact.IsPlannedProductionTime == true) != (fact.PlannedProductionScheduleAssignmentId is not null) ||
                fact.PlannedProductionScheduleAssignmentId is { IsEmpty: true } ||
                (fact.Key == MetricInputFactKeys.PlannedProductionDuration && fact.IsPlannedProductionTime != true))
            {
                throw new InvalidDataException("Invalid duration or eligibility evidence in the operand contribution set.");
            }
            if (fact.Key == MetricInputFactKeys.RunningDuration && fact.IsPlannedProductionTime == false &&
                (offending is null || input.Position.Value < offending.Position.Value))
            {
                offending = input;
            }
        }
        return offending is null ? null : new AvailabilityScopeConflictEvidenceV1(revision,
            new OperationalMetricComponent("ActualProductionTime", numerator.SourceIdentity, numerator.Dimension, numerator.Aggregate),
            new OperationalMetricComponent("PlannedOperatingTime", denominator.SourceIdentity, denominator.Dimension, denominator.Aggregate),
            offending);

        void ValidateAggregate(OperationalMetricComponent component, string key)
        {
            var aggregate = request.EvaluationKey.PeriodId switch
            {
                OperationalMetricPeriodId.Shift shift => validated.ShiftContributions.SingleOrDefault(c =>
                    c.Key == new ShiftMetricAggregateKey(request.EvaluationKey.MachineId, shift.ShiftOccurrenceId, key))?.Value,
                OperationalMetricPeriodId.ProductionDay day => validated.ProductionDayContributions.SingleOrDefault(c =>
                    c.Key == new ProductionDayMetricAggregateKey(request.EvaluationKey.MachineId, day.ProductionDayId, key))?.Value,
                _ => null,
            };
            if (component.SourceIdentity.ProcessorId != revision.ProcessorId ||
                component.SourceIdentity.MachineId != request.EvaluationKey.MachineId ||
                component.SourceIdentity.PeriodId != request.EvaluationKey.PeriodId ||
                component.Dimension != MetricDimension.Duration || aggregate is null || component.Aggregate != aggregate)
            {
                throw new InvalidDataException("Conflict witness contribution membership does not reproduce the exact operand aggregate.");
            }
        }
    }
}
