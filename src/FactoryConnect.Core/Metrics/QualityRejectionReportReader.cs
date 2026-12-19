using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public enum QualityReportLevel { Machine, Line, Factory }
public sealed record QualityRejectionReport(SiteId SiteId, MachineId? MachineId,
    ProductionLineId? ProductionLineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences, QualityRejectionResult Metrics);

public sealed class QualityRejectionReportReader(
    IProductionDayShiftOperationalMetricReader shifts, QualityRejectionEvidenceReader evidence)
{
    public async ValueTask<IReadOnlyList<QualityRejectionReport>> ReadAsync(
        ProductionDayShiftOperationalMetricQuery query, QualityReportLevel level,
        CancellationToken cancellationToken)
    {
        ValidateHistoricalSelection(query);
        if (!Enum.IsDefined(level))
            throw new ArgumentOutOfRangeException(nameof(level));
        var rows = await ReadOperandsAsync(query, cancellationToken);
        return rows.GroupBy(x => (x.ProductionDayId.SiteId,
                Machine: level == QualityReportLevel.Machine ? (MachineId?)x.Source.MachineId : null,
                Line: level == QualityReportLevel.Line ? (ProductionLineId?)x.ProductionLineId : null))
            .Select(group => new QualityRejectionReport(group.Key.SiteId, group.Key.Machine, group.Key.Line,
                group.Min(x => x.ProductionDayId.BusinessDate),
                group.Max(x => x.ProductionDayId.BusinessDate),
                group.Count(x => x.IsScheduled),
                group.Count(x => x.Operands is not null),
                QualityRejectionCalculator.Calculate(group.Where(x => x.IsScheduled)
                    .Select(x => x.Operands).ToArray()))).ToArray();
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

    private sealed record QualityRow(
        OperationalMetricReportingSource Source,
        ProductionDayId ProductionDayId,
        ProductionLineId ProductionLineId,
        bool IsScheduled,
        QualityQuantityOperands? Operands);

    private async ValueTask<IReadOnlyList<QualityRow>> ReadOperandsAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned ||
            query.Metrics is not null || query.Statuses is not null)
            throw new ArgumentException("Aggregate reporting requires unfiltered, unpartitioned shift evidence.", nameof(query));

        var covered = await shifts.ReadWithRosterCoverageAsync(
            query, cancellationToken).ConfigureAwait(false);
        var reports = covered.Reports;
        var emptyDays = AggregateRosterCoverage.Validate(
            query, covered, cancellationToken);

        if (emptyDays is null)
            return [];

        var evidenceReports = reports.Select(row => row.SourceRevision is null ? null :
            new ShiftOperationalMetricReport(row.Source.ProcessorId, row.Source.MachineId,
                row.ShiftOccurrenceId, row.ContextKey, row.SourceRevision, row.Metrics)).ToArray();
        var operands = await evidence.ReadManyAsync(evidenceReports, cancellationToken).ConfigureAwait(false);
        if (operands.Count != reports.Count)
            throw new InvalidDataException("Quality evidence returned a misaligned batch.");

        return reports.Select((row, index) =>
                new QualityRow(row.Source, row.ProductionDayId,
                    row.ProductionLineId, true, operands[index]))
            .Concat(emptyDays.Select(day =>
                new QualityRow(day.Source, day.ProductionDayId,
                    day.ProductionLineId, false, null)))
            .ToArray();
    }
}
