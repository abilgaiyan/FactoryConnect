using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public enum DowntimeReportLevel { Machine, Line, Factory }
public sealed record DowntimeReport(SiteId SiteId, MachineId? MachineId,
    ProductionLineId? ProductionLineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences, DowntimeReconciliationResult? Metrics)
{
    public DowntimeAvailabilityVerification? AvailabilityVerification { get; init; }
}

/// <summary>Counts of scheduled occurrences by availability publication authority.
/// Qualification of downtime quantities remains a separate count.</summary>
public sealed record DowntimeAvailabilityVerification(int StrictOccurrences, int PendingOccurrences,
    int VerifiedOccurrences, int InvalidOccurrences, int MissingOccurrences);

public interface IHistoricalShiftDowntimeReader
{
    Task<DowntimeReconciliationResult?> ReadAsync(ShiftOperationalMetricReport report, CancellationToken cancellationToken);

    async Task<IReadOnlyList<DowntimeReconciliationResult?>> ReadManyAsync(
        IReadOnlyList<ShiftOperationalMetricReport?> reports, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new DowntimeReconciliationResult?[reports.Count];
        for (var i = 0; i < reports.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reports[i] is { } report)
                results[i] = await ReadAsync(report, cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return results;
    }
}

public interface ICombinedHistoricalShiftDowntimeReader : IHistoricalShiftDowntimeReader
{
    Task<IReadOnlyList<DowntimeReconciliationResult?>> ReadWithAvailabilityAsync(
        IReadOnlyList<ShiftOperationalMetricReport?> reports,
        IReadOnlyList<AvailabilityLossOperands?> availability, CancellationToken cancellationToken);
}

public sealed class DowntimeReportReader(
    IProductionDayShiftOperationalMetricReader shifts, IHistoricalShiftDowntimeReader evidence)
{
    private static readonly System.Diagnostics.ActivitySource ProfileSource = new("FactoryConnect.Reporting");

    public async ValueTask<IReadOnlyList<DowntimeReport>> ReadAsync(
        ProductionDayShiftOperationalMetricQuery query, DowntimeReportLevel level,
        CancellationToken cancellationToken)
    {
        using var reportSpan = ProfileSource.StartActivity("downtime.report");
        ValidateHistoricalSelection(query);
        if (!Enum.IsDefined(level))
            throw new ArgumentOutOfRangeException(nameof(level));
        var rows = await ReadOperandsAsync(query, cancellationToken);
        using var aggregateSpan = ProfileSource.StartActivity("downtime.aggregate");
        return rows.GroupBy(x => (x.ProductionDayId.SiteId,
                Machine: level == DowntimeReportLevel.Machine ? (MachineId?)x.Source.MachineId : null,
                Line: level == DowntimeReportLevel.Line ? (ProductionLineId?)x.ProductionLineId : null))
            .Select(group => new DowntimeReport(group.Key.SiteId, group.Key.Machine, group.Key.Line,
                group.Min(x => x.ProductionDayId.BusinessDate),
                group.Max(x => x.ProductionDayId.BusinessDate),
                group.Count(x => x.IsScheduled),
                group.Count(x => x.Operands is not null),
                DowntimeAggregateCalculator.Calculate(group.Where(x => x.IsScheduled)
                    .Select(x => x.Operands).ToArray()))
            {
                AvailabilityVerification = group.Any(x => x.IsScheduled && x.Authority != DowntimeAvailabilityAuthority.Strict)
                    ? new DowntimeAvailabilityVerification(
                        group.Count(x => x.IsScheduled && x.Authority == DowntimeAvailabilityAuthority.Strict),
                        group.Count(x => x.IsScheduled && x.Authority == DowntimeAvailabilityAuthority.Pending),
                        group.Count(x => x.IsScheduled && x.Authority == DowntimeAvailabilityAuthority.Verified),
                        group.Count(x => x.IsScheduled && x.Authority == DowntimeAvailabilityAuthority.Invalid),
                        group.Count(x => x.IsScheduled && x.Authority == DowntimeAvailabilityAuthority.Missing))
                    : null
            }).ToArray();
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

    private sealed record DowntimeRow(
        OperationalMetricReportingSource Source,
        ProductionDayId ProductionDayId,
        ProductionLineId ProductionLineId,
        bool IsScheduled,
        DowntimeReconciliationResult? Operands,
        DowntimeAvailabilityAuthority Authority);

    private async ValueTask<IReadOnlyList<DowntimeRow>> ReadOperandsAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned ||
            query.Metrics is not null || query.Statuses is not null)
            throw new ArgumentException("Aggregate reporting requires unfiltered, unpartitioned shift evidence.", nameof(query));

        using var rosterSpan = ProfileSource.StartActivity("downtime.roster");
        var combined = shifts is ProductionDayShiftOperationalMetricReader roster &&
            evidence is ICombinedHistoricalShiftDowntimeReader
            ? await roster.ReadWithAvailabilityAsync(query, cancellationToken).ConfigureAwait(false)
            : null;
        var covered = combined?.Coverage ?? await shifts.ReadWithRosterCoverageAsync(
            query, cancellationToken).ConfigureAwait(false);
        rosterSpan?.Stop();
        var reports = covered.Reports;
        var emptyDays = AggregateRosterCoverage.Validate(
            query, covered, cancellationToken);

        if (emptyDays is null)
            return [];

        var rows = reports.ToArray();
        var requests = rows.Select(row => row.SourceRevision is null ||
            combined?.Authorities[row] == DowntimeAvailabilityAuthority.Invalid ? null :
            new ShiftOperationalMetricReport(row.Source.ProcessorId, row.Source.MachineId,
                row.ShiftOccurrenceId, row.ContextKey, row.SourceRevision, row.Metrics)).ToArray();
        var operands = combined is { } paired && evidence is ICombinedHistoricalShiftDowntimeReader combinedReader
            ? await combinedReader.ReadWithAvailabilityAsync(requests,
                rows.Select(row => paired.Availability[row]).ToArray(), cancellationToken).ConfigureAwait(false)
            : await evidence.ReadManyAsync(requests, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (operands.Count != rows.Length)
            throw new InvalidDataException("Historical downtime batch result count mismatch.");
        var results = new List<DowntimeRow>();
        for (var i = 0; i < rows.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = rows[i];
            results.Add(new(row.Source, row.ProductionDayId,
                row.ProductionLineId, true, requests[i] is null ? null : operands[i],
                combined?.Authorities[row] ?? DowntimeAvailabilityAuthority.Strict));
        }
        results.AddRange(emptyDays.Select(day =>
            new DowntimeRow(day.Source, day.ProductionDayId,
                day.ProductionLineId, false, null, DowntimeAvailabilityAuthority.Strict)));

        return results;
    }
}
