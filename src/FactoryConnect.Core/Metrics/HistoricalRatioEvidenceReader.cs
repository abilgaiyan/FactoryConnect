using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Reads only eligible ratio evidence, retaining the exact summary revision and occurrence identity.</summary>
internal static class HistoricalRatioEvidenceReader
{
    internal static async ValueTask<AggregateOeeMetricEvidence?> ReadAsync(IOperationalMetricReportReader reader,
        ShiftOperationalMetricReport report, OperationalMetricDefinitionId id, CancellationToken cancellationToken,
        IAggregateOeePublishedEvidenceReader? publishedEvidence = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (publishedEvidence is not null && publishedEvidence.CanRead(report.ProcessorId))
            return (await ReadManyAsync(reader, [report], id, cancellationToken, publishedEvidence).ConfigureAwait(false))[0];
        var summary = EligibleSummary(report, id);
        if (summary is null) return null;
        var key = Key(report, id);
        var detail = await reader.ReadMetricDetailAsync(report.ProcessorId, report.MachineId,
            key.PeriodId, report.ContextKey, id, cancellationToken).ConfigureAwait(false);
        var evidence = detail is null ? null : AggregateOeeMetricEvidence.FromDetail(detail);
        return Matches(report, summary, key, evidence) ? evidence : null;
    }

    internal static async ValueTask<AggregateOeeMetricEvidence?[]> ReadManyAsync(IOperationalMetricReportReader reader,
        IReadOnlyList<ShiftOperationalMetricReport?> reports, OperationalMetricDefinitionId id,
        CancellationToken cancellationToken, IAggregateOeePublishedEvidenceReader? publishedEvidence = null)
    {
        ArgumentNullException.ThrowIfNull(reports);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new AggregateOeeMetricEvidence?[reports.Count];
        var groups = reports.Select((report, index) => (Report: report, Index: index,
                Summary: report is null ? null : EligibleSummary(report, id)))
            .Where(item => item.Summary is not null)
            .GroupBy(item => (item.Report!.ProcessorId, item.Report!.MachineId));
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var keys = group.Select(item => Key(item.Report!, id)).Distinct().ToArray();
            var requested = keys.ToHashSet();
            IReadOnlyList<AggregateOeeMetricEvidence> details;
            if (publishedEvidence is not null && publishedEvidence.CanRead(group.Key.ProcessorId))
                details = await publishedEvidence.ReadAsync(group.Key.ProcessorId, keys, cancellationToken).ConfigureAwait(false);
            else
                details = (await reader.ReadMetricDetailsAsync(group.Key.ProcessorId, keys, cancellationToken)
                    .ConfigureAwait(false)).Select(AggregateOeeMetricEvidence.FromDetail).ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            var byKey = new Dictionary<OperationalMetricEvaluationKey, AggregateOeeMetricEvidence>();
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

    internal static AggregateOeeMetricEvidence? MaterializeCombined(ShiftOperationalMetricReport report,
        OperationalMetricDefinitionId id, OperationalMetricReportDetail detail)
    {
        var summary = EligibleSummary(report, id);
        if (summary is null) return null;
        var evidence = AggregateOeeMetricEvidence.FromDetail(detail);
        return Matches(report, summary, Key(report, id), evidence) ? evidence : null;
    }

    internal static AggregateOeeMetricEvidence? MaterializeCandidate(ShiftOperationalMetricReport report,
        OperationalMetricDefinitionId id, AggregateOeeMetricEvidence evidence)
    {
        var summary = EligibleSummary(report, id);
        return summary is not null && Matches(report, summary, Key(report, id), evidence) ? evidence : null;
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
        OperationalMetricEvaluationKey key, AggregateOeeMetricEvidence? detail) =>
        detail is not null && detail.ProcessorId == report.ProcessorId && detail.Key == key &&
        detail.SourceRevision == report.SourceRevision && detail.Status == summary.Status &&
        detail.Value == summary.Value && detail.ReasonCode == summary.ReasonCode &&
        detail.ReasonOperandName == summary.ReasonOperandName && detail.Unit == OperationalMetricUnits.Ratio;
}
