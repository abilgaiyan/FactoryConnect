using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public sealed class AggregateOeeEvidenceReader(IOperationalMetricReportReader reader)
{
    private static readonly OperationalMetricDefinitionId[] Definitions =
    [
        BuiltInOperationalMetricDefinitions.AvailabilityId, BuiltInOperationalMetricDefinitions.PerformanceId,
        BuiltInOperationalMetricDefinitions.QualityId, BuiltInOperationalMetricDefinitions.OeeId
    ];

    public async ValueTask<AggregateOeeOperands?> ReadAsync(
        ShiftOperationalMetricReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        return (await ReadManyAsync([report], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>One exact-key evidence batch per machine/processor, with an aligned result per occurrence.</summary>
    public async ValueTask<IReadOnlyList<AggregateOeeOperands?>> ReadManyAsync(
        IReadOnlyList<ShiftOperationalMetricReport?> reports, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new AggregateOeeOperands?[reports.Count];
        var groups = reports.Select((report, index) => (Report: report, Index: index))
            .Where(item => item.Report is not null && item.Report.ContextKey == OperationalMetricEvaluationContextKey.Unpartitioned)
            .GroupBy(item => (item.Report!.ProcessorId, item.Report!.MachineId));
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var keys = group.SelectMany(item => Keys(item.Report!)).Distinct().ToArray();
            if (keys.Length == 0) continue;
            var requested = keys.ToHashSet();
            var details = await reader.ReadMetricDetailsAsync(group.Key.ProcessorId, keys, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var byKey = new Dictionary<OperationalMetricEvaluationKey, OperationalMetricReportDetail>();
            foreach (var detail in details)
            {
                if (detail.ProcessorId != group.Key.ProcessorId || !requested.Contains(detail.Key) ||
                    !byKey.TryAdd(detail.Key, detail))
                    throw new InvalidDataException("Aggregate evidence reader received foreign or duplicate metric identity.");
            }
            foreach (var item in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results[item.Index] = Materialize(item.Report!, byKey);
            }
        }
        return results;
    }

    private static IEnumerable<OperationalMetricEvaluationKey> Keys(ShiftOperationalMetricReport report)
    {
        var period = new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId);
        return Definitions.Where(id => report.Metrics.SingleOrDefault(x => x.DefinitionId == id)
                is { Status: OperationalMetricEvaluationStatus.Calculated })
            .Select(id => new OperationalMetricEvaluationKey(report.MachineId, period, id, report.ContextKey));
    }

    private static AggregateOeeOperands? Materialize(ShiftOperationalMetricReport report,
        IReadOnlyDictionary<OperationalMetricEvaluationKey, OperationalMetricReportDetail> details)
    {
        var period = new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId);
        OperationalMetricReportDetail? Read(OperationalMetricDefinitionId id)
        {
            var summary = report.Metrics.SingleOrDefault(x => x.DefinitionId == id);
            if (summary is null || summary.Status != OperationalMetricEvaluationStatus.Calculated)
                return null;
            details.TryGetValue(new OperationalMetricEvaluationKey(report.MachineId, period, id, report.ContextKey), out var detail);
            return detail is not null && detail.ProcessorId == report.ProcessorId &&
                detail.Key == new OperationalMetricEvaluationKey(report.MachineId, period, id, report.ContextKey) &&
                detail.SourceRevision == report.SourceRevision &&
                detail.Status == summary.Status && detail.Value == summary.Value &&
                detail.Unit == OperationalMetricUnits.Ratio ? detail : null;
        }
        var availability = Read(BuiltInOperationalMetricDefinitions.AvailabilityId);
        var performance = Read(BuiltInOperationalMetricDefinitions.PerformanceId);
        var quality = Read(BuiltInOperationalMetricDefinitions.QualityId);
        var oee = Read(BuiltInOperationalMetricDefinitions.OeeId);
        if (availability is null || performance is null || quality is null || oee is null)
            return null;
        static decimal? Operand(OperationalMetricReportDetail detail, string name, string unit)
        {
            var evidence = detail.OperandEvidence.SingleOrDefault(x => x.OperandName == name);
            return evidence is not null && evidence.Unit == unit ? evidence.Value : null;
        }
        var actual = Operand(availability, "ActualProductionTime", MetricInputFactUnits.Seconds);
        var planned = Operand(availability, "PlannedOperatingTime", MetricInputFactUnits.Seconds);
        var performanceActual = Operand(performance, "ActualProductionTime", MetricInputFactUnits.Seconds);
        var ideal = Operand(performance, "IdealProductionDuration", MetricInputFactUnits.Seconds);
        var good = Operand(quality, "GoodQuantity", MetricInputFactUnits.Count);
        var total = Operand(quality, "TotalQuantity", MetricInputFactUnits.Count);
        if (actual is null || planned is null || ideal is null || good is null || total is null ||
            actual != performanceActual || actual < 0 || planned < actual || ideal < 0 ||
            good < 0 || total < good)
            return null;
        return new(actual.Value, planned.Value, ideal.Value, good.Value, total.Value);
    }
}
