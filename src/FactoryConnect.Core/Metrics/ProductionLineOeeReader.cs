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

public sealed record HistoricalMachineOeeReport(
    SiteId SiteId, MachineId MachineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences, AggregateOeeResult Metrics);

public sealed record HistoricalLineOeeReport(
    SiteId SiteId, ProductionLineId ProductionLineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences, AggregateOeeResult Metrics);

public sealed record HistoricalSelectedOeeReport(
    DateOnly From, DateOnly Through, int ExpectedOccurrences,
    int QualifiedOccurrences, AggregateOeeResult Metrics);

/// <summary>Aggregates the requested machine roster, not an inferred complete factory inventory.</summary>
public sealed class ProductionLineOeeReader(
    IProductionDayShiftOperationalMetricReader shifts,
    AggregateOeeEvidenceReader evidence)
{
    public async ValueTask<IReadOnlyList<ProductionLineOeeReport>> ReadAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => (x.Report.ProductionDayId, x.Report.ProductionLineId))
            .Select(group => new ProductionLineOeeReport(group.Key.ProductionDayId, group.Key.ProductionLineId,
                group.Count(), group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Select(x => x.Operands).ToArray()))).ToArray();
    }

    public async ValueTask<IReadOnlyList<FactoryOeeReport>> ReadFactoryAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => x.Report.ProductionDayId)
            .Select(group => new FactoryOeeReport(group.Key, group.Count(),
                group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Select(x => x.Operands).ToArray()))).ToArray();
    }

    public async ValueTask<IReadOnlyList<HistoricalFactoryOeeReport>> ReadHistoricalFactoryAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => x.Report.ProductionDayId.SiteId)
            .Select(group => new HistoricalFactoryOeeReport(group.Key,
                group.Min(x => x.Report.ProductionDayId.BusinessDate),
                group.Max(x => x.Report.ProductionDayId.BusinessDate),
                group.Count(), group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Select(x => x.Operands).ToArray()))).ToArray();
    }

    public async ValueTask<IReadOnlyList<HistoricalMachineOeeReport>> ReadHistoricalMachinesAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => (x.Report.ProductionDayId.SiteId, x.Report.Source.MachineId))
            .Select(group => new HistoricalMachineOeeReport(group.Key.SiteId, group.Key.MachineId,
                group.Min(x => x.Report.ProductionDayId.BusinessDate),
                group.Max(x => x.Report.ProductionDayId.BusinessDate),
                group.Count(), group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Select(x => x.Operands).ToArray()))).ToArray();
    }

    public async ValueTask<IReadOnlyList<HistoricalLineOeeReport>> ReadHistoricalLinesAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => (x.Report.ProductionDayId.SiteId, x.Report.ProductionLineId))
            .Select(group => new HistoricalLineOeeReport(group.Key.SiteId, group.Key.ProductionLineId,
                group.Min(x => x.Report.ProductionDayId.BusinessDate),
                group.Max(x => x.Report.ProductionDayId.BusinessDate),
                group.Count(), group.Count(x => x.Operands is not null),
                AggregateOeeCalculator.Calculate(group.Select(x => x.Operands).ToArray()))).ToArray();
    }

    public async ValueTask<HistoricalSelectedOeeReport?> ReadHistoricalSelectedAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        var dates = query.Sources.Select(x => x.ProductionDayId.BusinessDate).Distinct().OrderBy(x => x).ToArray();
        if (dates.Length is < 1 or > 31 ||
            dates[^1].DayNumber - dates[0].DayNumber + 1 != dates.Length ||
            query.Sources.GroupBy(x => (x.Source, x.ProductionDayId.SiteId)).Any(g => g.Count() != dates.Length))
            throw new ArgumentException("Selected reporting requires complete source/day coverage across sites.", nameof(query));
        var rows = await ReadOperandsAsync(query, cancellationToken);
        if (rows.Count == 0) return null;
        return new HistoricalSelectedOeeReport(dates[0], dates[^1], rows.Count,
            rows.Count(x => x.Operands is not null),
            AggregateOeeCalculator.Calculate(rows.Select(x => x.Operands).ToArray()));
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

    private async ValueTask<IReadOnlyList<(ProductionDayShiftOperationalMetricReport Report, AggregateOeeOperands? Operands)>> ReadOperandsAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned ||
            query.Metrics is not null || query.Statuses is not null)
            throw new ArgumentException("Aggregate reporting requires unfiltered, unpartitioned shift evidence.", nameof(query));

        var reports = await shifts.ReadAsync(query, cancellationToken);
        var selected = query.Sources.Select(x => (x.Source, x.ProductionDayId)).ToHashSet();
        if (reports.Any(x => !selected.Contains((x.Source, x.ProductionDayId)) ||
            x.ContextKey != query.ContextKey) ||
            reports.GroupBy(x => (x.Source.MachineId, x.ShiftOccurrenceId)).Any(g => g.Count() > 1))
            throw new InvalidDataException("Aggregate reporting received foreign or duplicate shift occurrences.");

        // An empty machine roster cannot establish line membership from shift rows.
        // Withhold results rather than silently excluding an expected machine.
        if (!selected.SetEquals(reports.Select(x => (x.Source, x.ProductionDayId))))
            return [];

        var results = new List<(ProductionDayShiftOperationalMetricReport, AggregateOeeOperands?)>();
        foreach (var row in reports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var operands = row.SourceRevision is null ? null : await evidence.ReadAsync(
                new ShiftOperationalMetricReport(row.Source.ProcessorId, row.Source.MachineId,
                    row.ShiftOccurrenceId, row.ContextKey, row.SourceRevision, row.Metrics),
                cancellationToken);
            results.Add((row, operands));
        }
        return results;
    }
}
