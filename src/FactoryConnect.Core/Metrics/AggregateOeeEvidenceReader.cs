using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public sealed class AggregateOeeEvidenceReader(IOperationalMetricReportReader reader)
{
    public async ValueTask<AggregateOeeOperands?> ReadAsync(
        ShiftOperationalMetricReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned)
            return null;
        var period = new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId);
        OperationalMetricDefinitionId[] ids = [BuiltInOperationalMetricDefinitions.AvailabilityId,
            BuiltInOperationalMetricDefinitions.PerformanceId, BuiltInOperationalMetricDefinitions.QualityId,
            BuiltInOperationalMetricDefinitions.OeeId];
        var calculatedIds = ids.Where(id => report.Metrics.SingleOrDefault(x => x.DefinitionId == id)
            is { Status: OperationalMetricEvaluationStatus.Calculated }).ToArray();
        if (calculatedIds.Length == 0) return null;
        var details = await reader.ReadMetricDetailsAsync(report.ProcessorId, report.MachineId,
            period, report.ContextKey, calculatedIds, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        OperationalMetricReportDetail? Read(OperationalMetricDefinitionId id)
        {
            var summary = report.Metrics.SingleOrDefault(x => x.DefinitionId == id);
            if (summary is null || summary.Status != OperationalMetricEvaluationStatus.Calculated)
                return null;
            var detail = details.SingleOrDefault(x => x.Key.DefinitionId == id);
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
