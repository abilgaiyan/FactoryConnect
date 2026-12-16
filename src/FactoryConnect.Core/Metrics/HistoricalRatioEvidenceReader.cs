using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Reads only eligible ratio evidence, retaining the exact summary revision and occurrence identity.</summary>
internal static class HistoricalRatioEvidenceReader
{
    internal static async ValueTask<OperationalMetricReportDetail?> ReadAsync(IOperationalMetricReportReader reader,
        ShiftOperationalMetricReport report, OperationalMetricDefinitionId id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        var summary = EligibleSummary(report, id);
        if (summary is null) return null;
        var key = Key(report, id);
        var detail = await reader.ReadMetricDetailAsync(report.ProcessorId, report.MachineId,
            key.PeriodId, report.ContextKey, id, cancellationToken).ConfigureAwait(false);
        return Matches(report, summary, key, detail) ? detail : null;
    }

    internal static async ValueTask<OperationalMetricReportDetail?[]> ReadManyAsync(IOperationalMetricReportReader reader,
        IReadOnlyList<ShiftOperationalMetricReport?> reports, OperationalMetricDefinitionId id,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new OperationalMetricReportDetail?[reports.Count];
        var groups = reports.Select((report, index) => (Report: report, Index: index,
                Summary: report is null ? null : EligibleSummary(report, id)))
            .Where(item => item.Summary is not null)
            .GroupBy(item => (item.Report!.ProcessorId, item.Report!.MachineId));
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var keys = group.Select(item => Key(item.Report!, id)).Distinct().ToArray();
            var requested = keys.ToHashSet();
            var details = await reader.ReadMetricDetailsAsync(group.Key.ProcessorId, keys, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var byKey = new Dictionary<OperationalMetricEvaluationKey, OperationalMetricReportDetail>();
            foreach (var detail in details)
            {
                if (detail.ProcessorId != group.Key.ProcessorId || !requested.Contains(detail.Key) ||
                    !byKey.TryAdd(detail.Key, detail))
                    throw new InvalidDataException("Historical ratio evidence reader received foreign or duplicate metric identity.");
            }
            foreach (var item in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = Key(item.Report!, id);
                byKey.TryGetValue(key, out var detail);
                if (Matches(item.Report!, item.Summary!, key, detail))
                    results[item.Index] = detail;
            }
        }
        return results;
    }

    private static OperationalMetricEvaluationKey Key(ShiftOperationalMetricReport report, OperationalMetricDefinitionId id) =>
        new(report.MachineId, new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId), id, report.ContextKey);

    private static OperationalMetricReportItem? EligibleSummary(ShiftOperationalMetricReport report, OperationalMetricDefinitionId id)
    {
        if (report.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned) return null;
        var summary = report.Metrics.SingleOrDefault(x => x.DefinitionId == id);
        return summary is not null && (summary.Status == OperationalMetricEvaluationStatus.Calculated ||
            (summary.ReasonCode == OperationalMetricEvaluationReasonCode.ZeroDenominator && summary.Value is null))
            ? summary : null;
    }

    private static bool Matches(ShiftOperationalMetricReport report, OperationalMetricReportItem summary,
        OperationalMetricEvaluationKey key, OperationalMetricReportDetail? detail) =>
        detail is not null && detail.ProcessorId == report.ProcessorId && detail.Key == key &&
        detail.SourceRevision == report.SourceRevision && detail.Status == summary.Status &&
        detail.Value == summary.Value && detail.ReasonCode == summary.ReasonCode &&
        detail.ReasonOperandName == summary.ReasonOperandName && detail.Unit == OperationalMetricUnits.Ratio;
}
