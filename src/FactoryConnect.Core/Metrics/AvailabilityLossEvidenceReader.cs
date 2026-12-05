using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public sealed class AvailabilityLossEvidenceReader(IOperationalMetricReportReader reader)
{
    public async ValueTask<AvailabilityLossOperands?> ReadAsync(
        ShiftOperationalMetricReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned)
            return null;
        var id = BuiltInOperationalMetricDefinitions.AvailabilityId;
        var summary = report.Metrics.SingleOrDefault(x => x.DefinitionId == id);
        if (summary is null)
            return null;
        var zeroDenominator = summary.Status != OperationalMetricEvaluationStatus.Calculated &&
            summary.ReasonCode == OperationalMetricEvaluationReasonCode.ZeroDenominator &&
            summary.Value is null;
        if (summary.Status != OperationalMetricEvaluationStatus.Calculated && !zeroDenominator)
            return null;
        var period = new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId);
        var detail = await reader.ReadMetricDetailAsync(report.ProcessorId, report.MachineId,
            period, report.ContextKey, id, cancellationToken);
        if (detail is null || detail.ProcessorId != report.ProcessorId ||
            detail.Key != new OperationalMetricEvaluationKey(report.MachineId, period, id, report.ContextKey) ||
            detail.SourceRevision != report.SourceRevision || detail.Status != summary.Status ||
            detail.Value != summary.Value || detail.ReasonCode != summary.ReasonCode ||
            detail.ReasonOperandName != summary.ReasonOperandName || detail.Unit != OperationalMetricUnits.Ratio)
            return null;
        var running = detail.OperandEvidence.SingleOrDefault(x => x.OperandName == "ActualProductionTime");
        var planned = detail.OperandEvidence.SingleOrDefault(x => x.OperandName == "PlannedOperatingTime");
        if (running is null || planned is null || running.Unit != MetricInputFactUnits.Seconds ||
            planned.Unit != MetricInputFactUnits.Seconds || running.Dimension != MetricDimension.Duration ||
            planned.Dimension != MetricDimension.Duration || running.Value < 0 || planned.Value < running.Value)
            return null;
        if (zeroDenominator)
            return running.Value == 0 && planned.Value == 0 ? new(0, 0) : null;
        if (planned.Value == 0)
            return null;
        return Math.Round(running.Value / planned.Value, 8, MidpointRounding.ToEven) == detail.Value
            ? new(planned.Value, running.Value) : null;
    }
}
