using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public sealed class QualityRejectionEvidenceReader(IOperationalMetricReportReader reader)
{
    public async ValueTask<QualityQuantityOperands?> ReadAsync(
        ShiftOperationalMetricReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned)
            return null;
        var id = BuiltInOperationalMetricDefinitions.QualityId;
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
        var good = detail.OperandEvidence.SingleOrDefault(x => x.OperandName == "GoodQuantity");
        var total = detail.OperandEvidence.SingleOrDefault(x => x.OperandName == "TotalQuantity");
        if (good is null || total is null || good.Unit != MetricInputFactUnits.Count ||
            total.Unit != MetricInputFactUnits.Count || good.Dimension != MetricDimension.Quantity ||
            total.Dimension != MetricDimension.Quantity || good.Value < 0 || total.Value < good.Value)
            return null;
        if (zeroDenominator)
            return good.Value == 0 && total.Value == 0 ? new(0, 0) : null;
        if (total.Value == 0)
            return null;
        var result = QualityRejectionCalculator.Calculate([new(good.Value, total.Value)]);
        return result.Quality == detail.Value ? new(good.Value, total.Value) : null;
    }
}
