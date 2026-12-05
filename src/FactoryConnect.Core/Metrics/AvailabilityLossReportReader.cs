using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public enum AvailabilityLossReportLevel { Machine, Line, Factory }
public sealed record AvailabilityLossReport(SiteId SiteId, MachineId? MachineId,
    ProductionLineId? ProductionLineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences, AvailabilityLossResult Metrics);

public sealed class AvailabilityLossReportReader(
    IProductionDayShiftOperationalMetricReader shifts, AvailabilityLossEvidenceReader evidence)
{
    public async ValueTask<IReadOnlyList<AvailabilityLossReport>> ReadAsync(
        ProductionDayShiftOperationalMetricQuery query, AvailabilityLossReportLevel level,
        CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        if (!Enum.IsDefined(level))
            throw new ArgumentOutOfRangeException(nameof(level));
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => (x.Report.ProductionDayId.SiteId,
                Machine: level == AvailabilityLossReportLevel.Machine ? (MachineId?)x.Report.Source.MachineId : null,
                Line: level == AvailabilityLossReportLevel.Line ? (ProductionLineId?)x.Report.ProductionLineId : null))
            .Select(group => new AvailabilityLossReport(group.Key.SiteId, group.Key.Machine, group.Key.Line,
                group.Min(x => x.Report.ProductionDayId.BusinessDate),
                group.Max(x => x.Report.ProductionDayId.BusinessDate),
                group.Count(), group.Count(x => x.Operands is not null),
                AvailabilityLossCalculator.Calculate(group.Select(x => x.Operands).ToArray()))).ToArray();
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

    private async ValueTask<IReadOnlyList<(ProductionDayShiftOperationalMetricReport Report, AvailabilityLossOperands? Operands)>> ReadOperandsAsync(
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

        var results = new List<(ProductionDayShiftOperationalMetricReport, AvailabilityLossOperands?)>();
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
