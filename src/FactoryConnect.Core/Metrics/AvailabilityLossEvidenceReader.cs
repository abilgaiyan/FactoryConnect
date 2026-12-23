using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public sealed class AvailabilityLossEvidenceReader(IOperationalMetricReportReader reader,
    IAggregateOeePublishedEvidenceReader? publishedEvidence = null)
{
    public async ValueTask<AvailabilityLossOperands?> ReadAsync(
        ShiftOperationalMetricReport report, CancellationToken cancellationToken) =>
        Materialize(await HistoricalRatioEvidenceReader.ReadAsync(reader, report,
            BuiltInOperationalMetricDefinitions.AvailabilityId, cancellationToken, publishedEvidence).ConfigureAwait(false));

    public async ValueTask<IReadOnlyList<AvailabilityLossOperands?>> ReadManyAsync(
        IReadOnlyList<ShiftOperationalMetricReport?> reports, CancellationToken cancellationToken)
    {
        var details = await HistoricalRatioEvidenceReader.ReadManyAsync(reader, reports,
            BuiltInOperationalMetricDefinitions.AvailabilityId, cancellationToken, publishedEvidence).ConfigureAwait(false);
        return details.Select(Materialize).ToArray();
    }

    internal static AvailabilityLossOperands? MaterializeCombined(ShiftOperationalMetricReport report,
        OperationalMetricReportDetail detail) => Materialize(HistoricalRatioEvidenceReader.MaterializeCombined(
            report, BuiltInOperationalMetricDefinitions.AvailabilityId, detail));

    internal static AvailabilityLossOperands? MaterializeCandidate(ShiftOperationalMetricReport report,
        AggregateOeeMetricEvidence evidence) => Materialize(HistoricalRatioEvidenceReader.MaterializeCandidate(
            report, BuiltInOperationalMetricDefinitions.AvailabilityId, evidence));

    private static AvailabilityLossOperands? Materialize(AggregateOeeMetricEvidence? detail)
    {
        if (detail is null) return null;
        var zeroDenominator = detail.Status != OperationalMetricEvaluationStatus.Calculated;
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
