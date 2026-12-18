using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record SupervisorReplacementReportingSelection(
    ProductionDayShiftReportingSource Source, ProductionReferenceTimePublicationCut Cut,
    MachineShiftOccurrenceRosterRevision RosterRevision);

public sealed record SupervisorReplacementReportingOccurrence(
    ProductionDayShiftReportingSource Source, ProductionLineId Line, ShiftOccurrenceId Occurrence,
    AggregateOeeOperands Original, AggregateOeeOperands Prospective, bool IsReplacement);

public sealed record SupervisorReplacementUnscheduledDay(
    ProductionDayShiftReportingSource Source, ProductionLineId Line, MachineShiftOccurrenceRosterRevision RosterRevision);

public sealed record SupervisorReplacementReportingTotals(
    int Occurrences, AggregateOeeOperands Original, AggregateOeeOperands Prospective,
    AggregateOeeResult OriginalOee, AggregateOeeResult ProspectiveOee);

public sealed record SupervisorReplacementReportingGroup(
    SiteId Site, ProductionLineId? Line, DateOnly From, DateOnly Through,
    SupervisorReplacementReportingTotals Totals);

public sealed record SupervisorReplacementReportingQualification(
    Guid PreparationId, IReadOnlyList<SupervisorReplacementReportingSelection> Selection,
    IReadOnlyList<SupervisorReplacementReportingOccurrence> Occurrences,
    IReadOnlyList<SupervisorReplacementUnscheduledDay> UnscheduledDays,
    SupervisorReplacementReportingTotals Selected,
    IReadOnlyList<SupervisorReplacementReportingGroup> LineDays,
    IReadOnlyList<SupervisorReplacementReportingGroup> SiteDays,
    IReadOnlyList<SupervisorReplacementReportingGroup> HistoricalLines,
    IReadOnlyList<SupervisorReplacementReportingGroup> HistoricalSites);

/// <summary>
/// Qualification-only overlay of one reviewed correction on the explicitly selected
/// published report population. No inferred factory inventory or effective publication.
/// </summary>
public sealed class SqlServerSupervisorReplacementReportingQualificationReader(string connectionString)
{
    /// <summary>Checks current candidate/review heads before and after the isolated
    /// reporting qualification. This observation is not a durable activation permit.</summary>
    public async Task<SupervisorReplacementReportingQualification> ReadCurrentAsync(Guid preparationId,
        ProductionDayShiftReportingSource correctedSource,
        IReadOnlyList<SupervisorReplacementReportingSelection> selection, CancellationToken cancellationToken = default)
    {
        var store = new SqlServerSupervisorReplacementPreparationStore(connectionString);
        var initial = await store.ReadCurrentAsync(preparationId, cancellationToken)
            ?? throw new InvalidOperationException("Current replacement preparation unavailable.");
        var result = await ReadAsync(preparationId, correctedSource, selection, cancellationToken);
        var final = await store.ReadCurrentAsync(preparationId, cancellationToken);
        if (initial != final)
            throw new InvalidOperationException("Replacement preparation changed during reporting qualification.");
        return result;
    }

    public async Task<SupervisorReplacementReportingQualification> ReadAsync(Guid preparationId,
        ProductionDayShiftReportingSource correctedSource,
        IReadOnlyList<SupervisorReplacementReportingSelection> selection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(correctedSource);
        ArgumentNullException.ThrowIfNull(selection);
        var inputs = selection.ToArray();
        if (inputs.Length == 0 || inputs.Length > ProductionLineOeeReader.MaxCompletionQualifiedMachineDays ||
            inputs.Any(item => item is null || item.Source is null || item.Cut is null || item.RosterRevision is null ||
                item.Cut.MetricInputStreamId.MachineId != item.Source.Source.MachineId))
            throw new ArgumentException("A bounded exact machine-day selection is required.", nameof(selection));
        var query = new ProductionDayShiftOperationalMetricQuery(inputs.Select(item => item.Source),
            OperationalMetricEvaluationContextKey.Unpartitioned);
        var dates = inputs.Select(item => item.Source.ProductionDayId.BusinessDate).Distinct().Order().ToArray();
        if (dates.Length > 31 || dates[^1].DayNumber - dates[0].DayNumber + 1 != dates.Length ||
            inputs.GroupBy(item => (item.Source.Source, item.Source.ProductionDayId.SiteId))
                .Any(group => group.Count() != dates.Length) ||
            inputs.GroupBy(item => item.Source.Source.MachineId).Any(group =>
                group.Select(item => item.Source.Source).Distinct().Count() != 1))
            throw new ArgumentException("A contiguous, rectangular source/day selection is required.", nameof(selection));
        var bySource = inputs.ToDictionary(item => item.Source);
        if (!bySource.TryGetValue(correctedSource, out var corrected))
            throw new ArgumentException("The corrected machine-day must be in the selection.", nameof(correctedSource));

        var rosterStore = new SqlServerMachineShiftOccurrenceRosterStore(connectionString);
        var rosters = new Dictionary<ProductionDayShiftReportingSource, MachineShiftOccurrenceRoster>();
        var transitions = new SqlServerProductionReferenceTimePublicationTransitionStore(connectionString);
        foreach (var input in inputs)
        {
            var roster = await rosterStore.ReadAsync(input.Source.Source.MachineId, input.Source.ProductionDayId, cancellationToken);
            if (roster is null || roster.Revision != input.RosterRevision ||
                roster.Occurrences.Zip(roster.Occurrences.Skip(1)).Any(pair =>
                    pair.First.ShiftOccurrenceId.EndsAtUtc > pair.Second.ShiftOccurrenceId.StartsAtUtc))
                throw new InvalidOperationException("Expected non-overlapping roster coverage is unavailable.");
            rosters.Add(input.Source, roster);
            var transition = await transitions.ReadAsync(input.Cut.MetricAggregationProcessorId,
                input.Cut.MetricAggregationPosition, cancellationToken);
            if (transition is not { IsCompleted: true } || transition.CompletedReferenceTimeRevision != input.Cut.ReferenceTimeRevision)
                throw new InvalidOperationException("Expected completed reporting pair is unavailable.");
        }

        // Across-day overlap is as unsafe as within-day overlap, even when the
        // overlapping shifts have different occurrence identities.
        foreach (var machine in rosters.Values.GroupBy(item => item.MachineId))
        {
            var shifts = machine.SelectMany(item => item.Occurrences).Select(item => item.ShiftOccurrenceId)
                .OrderBy(item => item.StartsAtUtc).ToArray();
            if (shifts.Zip(shifts.Skip(1)).Any(pair => pair.First.EndsAtUtc > pair.Second.StartsAtUtc))
                throw new InvalidOperationException("Selected machine occurrences overlap across production days.");
        }
        if (rosters[correctedSource].Occurrences.Count == 0)
            throw new InvalidOperationException("The corrected production day cannot be unscheduled.");

        var correction = await new SqlServerSupervisorReplacementOeeQualificationReader(connectionString)
            .ReadAsync(preparationId, corrected.Cut, corrected.RosterRevision, cancellationToken);
        if (correction.Day.Period != new OperationalMetricPeriodId.ProductionDay(correctedSource.ProductionDayId))
            throw new InvalidOperationException("Replacement preparation belongs to a different production day.");
        var correctedByPeriod = correction.HistoricalDayOccurrences.ToDictionary(item => item.Period);

        var metricReader = new OperationalMetricReportReader(new SqlServerOperationalMetricProjectionQueryReader(connectionString));
        var coverage = await new ProductionDayShiftOperationalMetricReader(rosterStore, metricReader)
            .ReadWithRosterCoverageAsync(query, cancellationToken);
        var reports = coverage.Reports;
        var expected = rosters.SelectMany(pair => pair.Value.Occurrences.Select(item =>
            (pair.Key.Source, pair.Key.ProductionDayId, item.ShiftOccurrenceId, item.ProductionLineId))).ToHashSet();
        var returned = reports.Select(item =>
            (item.Source, item.ProductionDayId, item.ShiftOccurrenceId, item.ProductionLineId)).ToArray();
        var emptyRosters = rosters.Where(pair => pair.Value.Occurrences.Count == 0).ToArray();
        var expectedEmpty = emptyRosters.Select(pair => (pair.Value.MachineId, pair.Value.ProductionDayId,
            pair.Value.ProductionLineId, pair.Value.Revision)).ToHashSet();
        var actualEmpty = coverage.EmptyRosters.Select(item =>
            (item.MachineId, item.ProductionDayId, item.ProductionLineId, item.Revision)).ToArray();
        if (coverage.EmptyRosters.Any(item => item.Occurrences.Count != 0) ||
            actualEmpty.Length != expectedEmpty.Count || !expectedEmpty.SetEquals(actualEmpty) ||
            returned.Length != expected.Count || !expected.SetEquals(returned) ||
            reports.GroupBy(item => (item.Source.MachineId, item.ShiftOccurrenceId)).Any(group => group.Count() != 1))
            throw new InvalidOperationException("Published reporting does not match the exact selected roster membership.");
        foreach (var report in reports)
        {
            var input = bySource[new ProductionDayShiftReportingSource(report.Source, report.ProductionDayId)];
            if (report.SourceRevision != input.Cut.AggregationRevision || report.ContextKey != query.ContextKey)
                throw new InvalidOperationException("Published reporting is not at the selected exact source revision.");
        }

        var reportOperands = await new AggregateOeeEvidenceReader(metricReader).ReadManyAsync(
            reports.Select(item => (ShiftOperationalMetricReport?)new ShiftOperationalMetricReport(item.Source.ProcessorId,
                item.Source.MachineId, item.ShiftOccurrenceId, item.ContextKey, item.SourceRevision!, item.Metrics)).ToArray(),
            cancellationToken, requireExactDependencies: true);
        var aggregateStore = new SqlServerMetricAggregationStore(connectionString);
        var projectionStore = new SqlServerOperationalMetricProjectionStore(connectionString);
        foreach (var entry in emptyRosters)
        {
            var input = bySource[entry.Key];
            await RequireCurrentEmptyProjectionAsync(input);
            await aggregateStore.RequireEmptyDayAtRevisionAsync(entry.Key.ProductionDayId,
                input.Cut.AggregationRevision, cancellationToken);
            if (await metricReader.ReadProductionDayAsync(entry.Key.Source.ProcessorId,
                    entry.Key.Source.MachineId, entry.Key.ProductionDayId, query.ContextKey, cancellationToken) is not null)
                throw new InvalidOperationException("An empty roster cannot conceal a published production-day report.");
        }
        var rows = new List<SupervisorReplacementReportingOccurrence>(reports.Count);
        for (var index = 0; index < reports.Count; index++)
        {
            var report = reports[index];
            var source = new ProductionDayShiftReportingSource(report.Source, report.ProductionDayId);
            var period = new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId);
            var operand = reportOperands[index] ?? throw new InvalidOperationException("Published OEE evidence is incomplete.");
            var canonical = source == correctedSource
                ? correctedByPeriod[period].Original
                : await SqlServerSupervisorReplacementOeeQualificationReader.ReadCanonicalOperandsAsync(
                    aggregateStore, bySource[source].Cut, period, cancellationToken);
            if (operand != canonical)
                throw new InvalidOperationException("Published OEE evidence disagrees with the exact paired historical operands.");
            var prospective = source == correctedSource ? correctedByPeriod[period].Prospective : operand;
            rows.Add(new(source, report.ProductionLineId, report.ShiftOccurrenceId, operand, prospective,
                source == correctedSource && period == correction.Shift.Period));
        }

        if (rows.Count(item => item.IsReplacement) != 1)
            throw new InvalidOperationException("Exactly one published occurrence must be replaced.");
        foreach (var group in rows.GroupBy(item => item.Source))
        {
            var day = group.Key == correctedSource ? correction.Day.Original :
                await SqlServerSupervisorReplacementOeeQualificationReader.ReadCanonicalOperandsAsync(aggregateStore,
                    bySource[group.Key].Cut, new OperationalMetricPeriodId.ProductionDay(group.Key.ProductionDayId), cancellationToken);
            if (SqlServerSupervisorReplacementOeeQualificationReader.Sum(group.Select(item => item.Original)) != day)
                throw new InvalidOperationException("Selected published shifts do not reconcile to canonical day operands.");
        }

        // Include explicit empty roster selections in the final revision check and
        // group date boundaries, but never create a synthetic production occurrence.
        foreach (var input in inputs)
        {
            var finalRoster = await rosterStore.ReadAsync(input.Source.Source.MachineId,
                input.Source.ProductionDayId, cancellationToken);
            if (finalRoster is null || finalRoster.Revision != input.RosterRevision)
                throw new InvalidOperationException("Selected roster changed during qualification.");
            if (finalRoster.Occurrences.Count == 0)
                await RequireCurrentEmptyProjectionAsync(input);
        }

        var unscheduled = emptyRosters.Select(pair => new SupervisorReplacementUnscheduledDay(
            pair.Key, pair.Value.ProductionLineId, pair.Value.Revision)).ToArray();
        var coverageGroups = rosters.Select(pair => (Source: pair.Key, Line: pair.Value.ProductionLineId)).ToArray();
        return new(preparationId, Array.AsReadOnly(inputs), rows.AsReadOnly(), Array.AsReadOnly(unscheduled), Totals(rows),
            coverageGroups.GroupBy(x => (x.Source.ProductionDayId, x.Line)).Select(g =>
                Group(g.Key.ProductionDayId.SiteId, g.Key.Line, g)).ToArray(),
            coverageGroups.GroupBy(x => x.Source.ProductionDayId).Select(g => Group(g.Key.SiteId, null, g)).ToArray(),
            coverageGroups.GroupBy(x => (x.Source.ProductionDayId.SiteId, x.Line)).Select(g =>
                Group(g.Key.SiteId, g.Key.Line, g)).ToArray(),
            coverageGroups.GroupBy(x => x.Source.ProductionDayId.SiteId).Select(g => Group(g.Key, null, g)).ToArray());

        SupervisorReplacementReportingGroup Group(SiteId site, ProductionLineId? line,
            IEnumerable<(ProductionDayShiftReportingSource Source, ProductionLineId Line)> group)
        {
            var sources = group.Select(item => item.Source).ToHashSet();
            return new(site, line, sources.Min(item => item.ProductionDayId.BusinessDate),
                sources.Max(item => item.ProductionDayId.BusinessDate),
                Totals(rows.Where(item => sources.Contains(item.Source)).ToArray()));
        }

        async Task RequireCurrentEmptyProjectionAsync(SupervisorReplacementReportingSelection input)
        {
            // An empty day has no shift detail to bind to a revision. Require
            // the current projection checkpoint at the supplied completed pair.
            var checkpoint = await projectionStore.ReadCheckpointAsync(input.Source.Source.ProcessorId,
                input.Cut.MetricInputStreamId, cancellationToken);
            if (checkpoint is null || checkpoint.SourceRevision != input.Cut.AggregationRevision)
                throw new InvalidOperationException("Empty roster qualification requires the current exact reporting checkpoint.");
        }
    }

    private static SupervisorReplacementReportingTotals Totals(IReadOnlyList<SupervisorReplacementReportingOccurrence> rows) =>
        new(rows.Count, SqlServerSupervisorReplacementOeeQualificationReader.Sum(rows.Select(item => item.Original)),
            SqlServerSupervisorReplacementOeeQualificationReader.Sum(rows.Select(item => item.Prospective)),
            AggregateOeeCalculator.Calculate(rows.Select(item => (AggregateOeeOperands?)item.Original).ToArray()),
            AggregateOeeCalculator.Calculate(rows.Select(item => (AggregateOeeOperands?)item.Prospective).ToArray()));
}
