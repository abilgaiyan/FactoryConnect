using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public sealed class QualityRejectionEvidenceReader(IOperationalMetricReportReader reader)
{
    public async ValueTask<QualityQuantityOperands?> ReadAsync(
        ShiftOperationalMetricReport report, CancellationToken cancellationToken) =>
        Materialize(await HistoricalRatioEvidenceReader.ReadAsync(reader, report,
            BuiltInOperationalMetricDefinitions.QualityId, cancellationToken).ConfigureAwait(false));

    public async ValueTask<IReadOnlyList<QualityQuantityOperands?>> ReadManyAsync(
        IReadOnlyList<ShiftOperationalMetricReport?> reports, CancellationToken cancellationToken)
    {
        var details = await HistoricalRatioEvidenceReader.ReadManyAsync(reader, reports,
            BuiltInOperationalMetricDefinitions.QualityId, cancellationToken).ConfigureAwait(false);
        return details.Select(Materialize).ToArray();
    }

    private static QualityQuantityOperands? Materialize(OperationalMetricReportDetail? detail)
    {
        if (detail is null) return null;
        var zeroDenominator = detail.Status != OperationalMetricEvaluationStatus.Calculated;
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
