using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Qualification-only OEE operands and results; never published metric projections.</summary>
public sealed record SupervisorReplacementOeePeriodPreview(
    OperationalMetricPeriodId Period, AggregateOeeOperands Original, AggregateOeeOperands Prospective)
{
    public AggregateOeeResult OriginalOee => AggregateOeeCalculator.Calculate([Original]);
    public AggregateOeeResult ProspectiveOee => AggregateOeeCalculator.Calculate([Prospective]);
}

public sealed record SupervisorReplacementOeeQualification(
    Guid PreparationId, ProductionReferenceTimePublicationCut Cut,
    MachineShiftOccurrenceRosterRevision RosterRevision,
    SupervisorReplacementOeePeriodPreview Shift, SupervisorReplacementOeePeriodPreview Day,
    IReadOnlyList<SupervisorReplacementOeePeriodPreview> HistoricalDayOccurrences)
{
    public AggregateOeeResult OriginalHistoricalDay => AggregateOeeCalculator.Calculate(
        HistoricalDayOccurrences.Select(item => (AggregateOeeOperands?)item.Original).ToArray());
    public AggregateOeeResult ProspectiveHistoricalDay => AggregateOeeCalculator.Calculate(
        HistoricalDayOccurrences.Select(item => (AggregateOeeOperands?)item.Prospective).ToArray());
}

/// <summary>
/// Reuses canonical historical component snapshots and the historical weighted OEE
/// calculator. The shadow substitution is never written or exposed by reporting.
/// </summary>
public sealed class SqlServerSupervisorReplacementOeeQualificationReader(string connectionString)
{
    private static readonly OperationalMetricOperandDefinition[] RequiredOperands =
        BuiltInOperationalMetricDefinitions.All
            .Where(definition => definition.Id == BuiltInOperationalMetricDefinitions.AvailabilityId ||
                definition.Id == BuiltInOperationalMetricDefinitions.PerformanceId ||
                definition.Id == BuiltInOperationalMetricDefinitions.QualityId)
            .SelectMany(definition => definition.Operands)
            .DistinctBy(operand => ((OperationalMetricOperandSource.Component)operand.Source).ComponentKey)
            .ToArray();

    public async Task<SupervisorReplacementOeeQualification> ReadAsync(
        Guid preparationId, ProductionReferenceTimePublicationCut cut,
        MachineShiftOccurrenceRosterRevision expectedRosterRevision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cut);
        ArgumentNullException.ThrowIfNull(expectedRosterRevision);
        var membership = await new SqlServerSupervisorReplacementPairedCutReader(connectionString)
            .ReadAsync(preparationId, cut, cancellationToken);
        var machine = cut.MetricInputStreamId.MachineId;
        var rosterStore = new SqlServerMachineShiftOccurrenceRosterStore(connectionString);
        var roster = await rosterStore.ReadAsync(machine, membership.ProductionDayId, cancellationToken);
        if (roster is null || roster.Revision != expectedRosterRevision)
            throw new InvalidOperationException("Expected historical roster revision is unavailable.");

        var occurrences = roster.Occurrences.Select(item => item.ShiftOccurrenceId).ToArray();
        // This qualification deliberately fails closed on absent/zero-evidence shifts
        // rather than treating unproved roster coverage as zero production.
        if (!occurrences.ToHashSet().SetEquals(membership.OriginalDayMembers.Select(item => item.Occurrence)) ||
            !occurrences.Contains(membership.CorrectedOccurrence) ||
            occurrences.Zip(occurrences.Skip(1)).Any(pair => pair.First.EndsAtUtc > pair.Second.StartsAtUtc))
            throw new InvalidOperationException("Complete non-overlapping historical roster membership is required.");

        var aggregateStore = new SqlServerMetricAggregationStore(connectionString);
        var shifts = new List<SupervisorReplacementOeePeriodPreview>(occurrences.Length);
        foreach (var occurrence in occurrences)
        {
            var original = SupervisorReplacementCutTotals.Sum(membership.OriginalDayMembers.Where(item => item.Occurrence == occurrence));
            var prospective = SupervisorReplacementCutTotals.Sum(membership.ProspectiveDayMembers.Where(item => item.Occurrence == occurrence));
            shifts.Add(await ReadPeriodAsync(new OperationalMetricPeriodId.Shift(occurrence), original, prospective));
        }
        var day = await ReadPeriodAsync(new OperationalMetricPeriodId.ProductionDay(membership.ProductionDayId),
            membership.OriginalDay, membership.ProspectiveDay);
        if (Sum(shifts.Select(item => item.Original)) != day.Original ||
            Sum(shifts.Select(item => item.Prospective)) != day.Prospective)
            throw new InvalidOperationException("Historical shift operands do not reconcile to the exact production day.");

        // The roster store exposes current revision only. Detect change during
        // qualification, rather than silently accepting a different revision.
        var finalRoster = await rosterStore.ReadAsync(machine, membership.ProductionDayId, cancellationToken);
        if (finalRoster is null || finalRoster.Revision != expectedRosterRevision)
            throw new InvalidOperationException("Historical roster changed during qualification.");
        return new(preparationId, cut, expectedRosterRevision,
            shifts.Single(item => item.Period == new OperationalMetricPeriodId.Shift(membership.CorrectedOccurrence)),
            day, shifts.AsReadOnly());

        async Task<SupervisorReplacementOeePeriodPreview> ReadPeriodAsync(
            OperationalMetricPeriodId period, SupervisorReplacementCutTotals original, SupervisorReplacementCutTotals prospective)
        {
            var canonical = await ReadCanonicalOperandsAsync(aggregateStore, cut, period, cancellationToken);
            if (canonical.GoodQuantity != original.Good ||
                canonical.TotalQuantity != original.Produced ||
                canonical.IdealProductionDuration != original.IdealProductionSeconds)
                throw new InvalidOperationException("Historical OEE operands disagree with the paired membership.");
            return new(period, canonical,
                new(canonical.ActualProductionTime, canonical.PlannedOperatingTime,
                    prospective.IdealProductionSeconds, prospective.Good, prospective.Produced));
        }
    }

    internal static async Task<AggregateOeeOperands> ReadCanonicalOperandsAsync(
        SqlServerMetricAggregationStore aggregateStore, ProductionReferenceTimePublicationCut cut,
        OperationalMetricPeriodId period, CancellationToken cancellationToken)
    {
        var machine = cut.MetricInputStreamId.MachineId;
        var key = new OperationalMetricEvaluationKey(machine, period, BuiltInOperationalMetricDefinitions.OeeId,
            OperationalMetricEvaluationContextKey.Unpartitioned);
        var snapshot = await aggregateStore.ReadAtRevisionAsync(
            new OperationalMetricComponentSnapshotRequest(key, cut.MetricAggregationProcessorId,
                RequiredOperands, includeAvailabilityScopeConflictEvidence: true),
            cut.AggregationRevision, cancellationToken);
        if (snapshot.Revision != cut.AggregationRevision || snapshot.EvaluationKey != key ||
            snapshot.AvailabilityScopeConflictEvidence is not null)
            throw new InvalidOperationException("Unqualified historical OEE component snapshot.");
        decimal Read(string componentKey)
        {
            var requirement = RequiredOperands.Single(item =>
                ((OperationalMetricOperandSource.Component)item.Source).ComponentKey == componentKey);
            var component = snapshot.Components.SingleOrDefault(item =>
                OperationalMetricComponentKeyMapping.Matches(componentKey, item.SourceIdentity.ComponentKey));
            if (component is null || component.Dimension != requirement.RequiredDimension ||
                component.Aggregate.Unit != requirement.RequiredUnit)
                throw new InvalidOperationException("Missing or inconsistent historical OEE operand: " + componentKey);
            return component.Aggregate.Value;
        }

        var actual = Read(MetricInputKeys.ActualProductionTime);
        var planned = Read(MetricInputKeys.PlannedOperatingTime);
        var good = Read(MetricInputKeys.GoodQuantity);
        var produced = Read(MetricInputKeys.ProducedQuantity);
        var ideal = Read(MetricInputKeys.ProductionReferenceTime);
        if (actual < 0 || planned < actual || good < 0 || produced < good || ideal < 0)
            throw new InvalidOperationException("Historical OEE operands outside the qualified domain.");
        return new(actual, planned, ideal, good, produced);
    }

    internal static AggregateOeeOperands Sum(IEnumerable<AggregateOeeOperands> operands)
    {
        var sum = new AggregateOeeOperands(0, 0, 0, 0, 0);
        foreach (var item in operands)
            sum = new(sum.ActualProductionTime + item.ActualProductionTime, sum.PlannedOperatingTime + item.PlannedOperatingTime,
                sum.IdealProductionDuration + item.IdealProductionDuration, sum.GoodQuantity + item.GoodQuantity,
                sum.TotalQuantity + item.TotalQuantity);
        return sum;
    }
}
