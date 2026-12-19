using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public sealed record ProductionLineOeeReport(
    ProductionDayId ProductionDayId, ProductionLineId ProductionLineId,
    int ExpectedOccurrences, int QualifiedOccurrences, AggregateOeeResult Metrics);

public sealed record FactoryOeeReport(
    ProductionDayId ProductionDayId, int ExpectedOccurrences, int QualifiedOccurrences,
    AggregateOeeResult Metrics);

public sealed record HistoricalFactoryOeeReport(
    SiteId SiteId, DateOnly From, DateOnly Through, int ExpectedOccurrences,
    int QualifiedOccurrences, AggregateOeeResult Metrics);

public sealed record OeeOccurrenceBlocker(string Code, OperationalMetricReportingSource Source, ProductionDayId ProductionDayId, ShiftOccurrenceId? ShiftOccurrenceId);

public sealed record HistoricalMachineOeeReport(
    SiteId SiteId, MachineId MachineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences, AggregateOeeResult Metrics, IReadOnlyList<OeeOccurrenceBlocker>? Blockers = null);

public sealed record HistoricalLineOeeReport(
    SiteId SiteId, ProductionLineId ProductionLineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences, AggregateOeeResult Metrics);

public sealed record HistoricalSelectedOeeReport(
    DateOnly From, DateOnly Through, int ExpectedOccurrences,
    int QualifiedOccurrences, AggregateOeeResult Metrics, IReadOnlyList<OeeOccurrenceBlocker>? Blockers = null);

/// <summary>Aggregates the requested machine roster, not an inferred complete factory inventory.</summary>
public sealed class ProductionLineOeeReader(
    IProductionDayShiftOperationalMetricReader shifts,
    AggregateOeeEvidenceReader evidence,
    IShiftCompletionOeeQualifier? completionQualifier = null)
{
    public async ValueTask<IReadOnlyList<ProductionLineOeeReport>> ReadAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => (x.ProductionDayId, x.ProductionLineId))
            .Select(group => new ProductionLineOeeReport(group.Key.ProductionDayId, group.Key.ProductionLineId,
                group.Count(x => x.IsScheduled), group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Where(x => x.IsScheduled).Select(x => x.Operands).ToArray()))).ToArray();
    }

    public async ValueTask<IReadOnlyList<FactoryOeeReport>> ReadFactoryAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => x.ProductionDayId)
            .Select(group => new FactoryOeeReport(group.Key, group.Count(x => x.IsScheduled),
                group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Where(x => x.IsScheduled).Select(x => x.Operands).ToArray()))).ToArray();
    }

    public async ValueTask<IReadOnlyList<HistoricalFactoryOeeReport>> ReadHistoricalFactoryAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => x.ProductionDayId.SiteId)
            .Select(group => new HistoricalFactoryOeeReport(group.Key,
                group.Min(x => x.ProductionDayId.BusinessDate),
                group.Max(x => x.ProductionDayId.BusinessDate),
                group.Count(x => x.IsScheduled), group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Where(x => x.IsScheduled).Select(x => x.Operands).ToArray()))).ToArray();
    }

    public async ValueTask<IReadOnlyList<HistoricalMachineOeeReport>> ReadHistoricalMachinesAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => (x.ProductionDayId.SiteId, x.Source.MachineId))
            .Select(group => new HistoricalMachineOeeReport(group.Key.SiteId, group.Key.MachineId,
                group.Min(x => x.ProductionDayId.BusinessDate),
                group.Max(x => x.ProductionDayId.BusinessDate),
                group.Count(x => x.IsScheduled), group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Where(x => x.IsScheduled).Select(x => x.Operands).ToArray()))).ToArray();
    }

    /// <summary>Completion-qualified OEE for one selected business date. Missing proof
    /// withholds the entire machine-day, while explicitly empty rosters remain unscheduled.</summary>
    public async ValueTask<IReadOnlyList<HistoricalMachineOeeReport>> ReadCompletionQualifiedMachinesAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        if (query.Sources.Select(x => x.ProductionDayId.BusinessDate).Distinct().Count() != 1)
            throw new ArgumentException("Completion qualification requires one business date.", nameof(query));
        var rows = await ReadOperandsAsync(query, cancellationToken, requireCompletion: true);
        return rows.GroupBy(x => (x.ProductionDayId.SiteId, x.Source.MachineId))
            .Select(group => new HistoricalMachineOeeReport(group.Key.SiteId, group.Key.MachineId,
                group.Min(x => x.ProductionDayId.BusinessDate), group.Max(x => x.ProductionDayId.BusinessDate),
                group.Count(x => x.IsScheduled), group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Where(x => x.IsScheduled).Select(x => x.Operands).ToArray()), Blockers(group))).ToArray();
    }

    public async ValueTask<IReadOnlyList<HistoricalLineOeeReport>> ReadHistoricalLinesAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => (x.ProductionDayId.SiteId, x.ProductionLineId))
            .Select(group => new HistoricalLineOeeReport(group.Key.SiteId, group.Key.ProductionLineId,
                group.Min(x => x.ProductionDayId.BusinessDate),
                group.Max(x => x.ProductionDayId.BusinessDate),
                group.Count(x => x.IsScheduled), group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Where(x => x.IsScheduled).Select(x => x.Operands).ToArray()))).ToArray();
    }

    // Cap opt-in per-occurrence SQL qualification until a batched proof reader is available.
    public const int MaxCompletionQualifiedMachineDays = 100;

    public ValueTask<HistoricalSelectedOeeReport?> ReadHistoricalSelectedAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken) =>
        ReadSelectedAsync(query, false, cancellationToken);

    public ValueTask<HistoricalSelectedOeeReport?> ReadCompletionQualifiedSelectedAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken) =>
        ReadSelectedAsync(query, true, cancellationToken);

    private async ValueTask<HistoricalSelectedOeeReport?> ReadSelectedAsync(
        ProductionDayShiftOperationalMetricQuery query, bool requireCompletion, CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        if (requireCompletion && query.Sources.Count > MaxCompletionQualifiedMachineDays)
            throw new ArgumentException("Completion-qualified reporting exceeds the machine-day limit.", nameof(query));
        var dates = query.Sources.Select(x => x.ProductionDayId.BusinessDate).Distinct().OrderBy(x => x).ToArray();
        if (dates.Length is < 1 or > 31 ||
            dates[^1].DayNumber - dates[0].DayNumber + 1 != dates.Length ||
            query.Sources.GroupBy(x => (x.Source, x.ProductionDayId.SiteId)).Any(g => g.Count() != dates.Length))
            throw new ArgumentException("Selected reporting requires complete source/day coverage across sites.", nameof(query));
        var rows = await ReadOperandsAsync(query, cancellationToken, requireCompletion);
        if (rows.Count == 0) return null;
        return new HistoricalSelectedOeeReport(dates[0], dates[^1], rows.Count(x => x.IsScheduled),
            rows.Count(x => x.Operands is not null),
            AggregateOeeCalculator.Calculate(rows.Where(x => x.IsScheduled).Select(x => x.Operands).ToArray()),
            requireCompletion ? Blockers(rows) : null);
    }

    private static void ValidateHistoricalSelection(ProductionDayShiftOperationalMetricQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        // Require a rectangular, contiguous selection per site: every selected source
        // must be represented on every requested production day.
        foreach (var site in query.Sources.GroupBy(x => x.ProductionDayId.SiteId))
        {
            var dates = site.Select(x => x.ProductionDayId.BusinessDate).Distinct().OrderBy(x => x).ToArray();
            if (dates.Length > 31 || dates[^1].DayNumber - dates[0].DayNumber + 1 != dates.Length ||
                site.GroupBy(x => x.Source).Any(g => g.Count() != dates.Length))
                throw new ArgumentException("Historical reporting requires contiguous dates and complete source/day selection.", nameof(query));
        }
    }

    private sealed record OeeRow(OperationalMetricReportingSource Source, ProductionDayId ProductionDayId,
        ProductionLineId ProductionLineId, bool IsScheduled, AggregateOeeOperands? Operands, string? Blocker = null, ShiftOccurrenceId? ShiftOccurrenceId = null);

    private static OeeOccurrenceBlocker[] Blockers(IEnumerable<OeeRow> rows) =>
        rows.Where(x => x.Blocker is not null)
            .Select(x => new OeeOccurrenceBlocker(x.Blocker!, x.Source, x.ProductionDayId, x.ShiftOccurrenceId)).ToArray();

    private async ValueTask<IReadOnlyList<OeeRow>> ReadOperandsAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken, bool requireCompletion = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned ||
            query.Metrics is not null || query.Statuses is not null)
            throw new ArgumentException("Aggregate reporting requires unfiltered, unpartitioned shift evidence.", nameof(query));

        var covered = await shifts.ReadWithRosterCoverageAsync(query, cancellationToken).ConfigureAwait(false);
        var reports = covered.Reports;
        var selected = query.Sources.Select(x => (x.Source, x.ProductionDayId)).ToHashSet();
        if (reports.Any(x => !selected.Contains((x.Source, x.ProductionDayId)) ||
            x.ContextKey != query.ContextKey) ||
            reports.GroupBy(x => (x.Source.MachineId, x.ShiftOccurrenceId)).Any(g => g.Count() > 1))
            throw new InvalidDataException("Aggregate reporting received foreign or duplicate shift occurrences.");

        // Only explicit, persisted empty roster coverage establishes a non-production day.
        // An absent row without such evidence still blocks the entire selection.
        var represented = reports.Select(x => (x.Source, x.ProductionDayId)).ToHashSet();
        var sourceByDay = query.Sources.ToDictionary(x => (x.Source.MachineId, x.ProductionDayId));
        var emptyRows = new List<OeeRow>();
        foreach (var roster in covered.EmptyRosters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (roster.Occurrences.Count != 0 ||
                !sourceByDay.TryGetValue((roster.MachineId, roster.ProductionDayId), out var selection) ||
                !represented.Add((selection.Source, roster.ProductionDayId)))
                throw new InvalidDataException("Aggregate reporting received foreign or conflicting empty roster coverage.");
            emptyRows.Add(new(selection.Source, roster.ProductionDayId, roster.ProductionLineId, false, null));
        }
        if (!selected.SetEquals(represented))
            return [];

        var occurrences = reports.Select(row => row.SourceRevision is null ? null :
            new ShiftOperationalMetricReport(row.Source.ProcessorId, row.Source.MachineId,
                row.ShiftOccurrenceId, row.ContextKey, row.SourceRevision, row.Metrics)).ToArray();
        var operands = (await evidence.ReadManyAsync(occurrences, cancellationToken, requireCompletion).ConfigureAwait(false)).ToArray();
        var blockers = new string?[reports.Count];
        if (requireCompletion)
        {
            var requests = new List<ShiftCompletionOeeRequest>();
            var indices = new List<int>();
            for (var index = 0; index < reports.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (operands[index] is not { } candidate)
                {
                    blockers[index] = reports[index].SourceRevision is null
                        ? "MetricProjectionUnavailable" : "MetricEvidenceUnqualified";
                    continue;
                }
                requests.Add(new(reports[index], candidate));
                indices.Add(index);
            }
            IReadOnlyList<ShiftCompletionOeeBlocker> results = completionQualifier is null
                ? Enumerable.Repeat(ShiftCompletionOeeBlocker.CompletionProofUnavailable, requests.Count).ToArray()
                : await completionQualifier.ReadBlockersAsync(requests, cancellationToken).ConfigureAwait(false);
            if (results.Count != requests.Count)
                throw new InvalidDataException("Completion qualification returned a misaligned batch.");
            for (var offset = 0; offset < indices.Count; offset++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var index = indices[offset];
                var blocker = results[offset];
                if (blocker != ShiftCompletionOeeBlocker.None)
                {
                    blockers[index] = blocker.ToString();
                    operands[index] = null;
                }
            }
        }
        return reports.Select((row, index) =>
            new OeeRow(row.Source, row.ProductionDayId, row.ProductionLineId, true, operands[index], blockers[index], row.ShiftOccurrenceId))
            .Concat(emptyRows).ToArray();
    }
}
