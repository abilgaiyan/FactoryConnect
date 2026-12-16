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
        IReadOnlyList<ShiftOperationalMetricReport?> reports, CancellationToken cancellationToken,
        bool requireExactDependencies = false)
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
                results[item.Index] = Materialize(item.Report!, byKey, requireExactDependencies);
            }
        }
        return results;
    }

    private static IEnumerable<OperationalMetricEvaluationKey> Keys(ShiftOperationalMetricReport report)
    {
        var period = new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId);
        return Definitions.Where(id => IsEligible(report.Metrics.SingleOrDefault(x => x.DefinitionId == id), id))
            .Select(id => new OperationalMetricEvaluationKey(report.MachineId, period, id, report.ContextKey));
    }

    private static bool IsEligible(OperationalMetricReportItem? summary, OperationalMetricDefinitionId id) =>
        summary is not null && (summary.Status == OperationalMetricEvaluationStatus.Calculated ||
            (summary.Status == OperationalMetricEvaluationStatus.Unavailable && summary.Value is null &&
                (id == BuiltInOperationalMetricDefinitions.OeeId
                    ? summary.ReasonCode == OperationalMetricEvaluationReasonCode.DependencyUnavailable
                    : id != BuiltInOperationalMetricDefinitions.AvailabilityId &&
                      summary.ReasonCode == OperationalMetricEvaluationReasonCode.ZeroDenominator)));

    private static AggregateOeeOperands? Materialize(ShiftOperationalMetricReport report,
        Dictionary<OperationalMetricEvaluationKey, OperationalMetricReportDetail> details, bool requireExactDependencies)
    {
        var period = new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId);
        OperationalMetricReportDetail? Read(OperationalMetricDefinitionId id)
        {
            var summary = report.Metrics.SingleOrDefault(x => x.DefinitionId == id);
            if (summary is null || !IsEligible(summary, id))
                return null;
            details.TryGetValue(new OperationalMetricEvaluationKey(report.MachineId, period, id, report.ContextKey), out var detail);
            return detail is not null && detail.ProcessorId == report.ProcessorId &&
                detail.Key == new OperationalMetricEvaluationKey(report.MachineId, period, id, report.ContextKey) &&
                detail.SourceRevision == report.SourceRevision &&
                detail.Status == summary.Status && detail.Value == summary.Value &&
                detail.ReasonCode == summary.ReasonCode && detail.ReasonOperandName == summary.ReasonOperandName &&
                detail.Unit == OperationalMetricUnits.Ratio ? detail : null;
        }
        var availability = Read(BuiltInOperationalMetricDefinitions.AvailabilityId);
        var performance = Read(BuiltInOperationalMetricDefinitions.PerformanceId);
        var quality = Read(BuiltInOperationalMetricDefinitions.QualityId);
        var oee = Read(BuiltInOperationalMetricDefinitions.OeeId);
        if (availability is null || performance is null || quality is null || oee is null)
            return null;
        static decimal? Operand(OperationalMetricReportDetail detail, string name, string unit, string componentKey)
        {
            var evidence = detail.OperandEvidence.SingleOrDefault(x => x.OperandName == name);
            var dimension = unit == MetricInputFactUnits.Count ? MetricDimension.Quantity : MetricDimension.Duration;
            return evidence is not null && evidence.Unit == unit && evidence.Dimension == dimension &&
                OperationalMetricComponentKeyMapping.Matches(componentKey, evidence.SourceIdentity.ComponentKey) ? evidence.Value : null;
        }
        var actual = Operand(availability, "ActualProductionTime", MetricInputFactUnits.Seconds, MetricInputKeys.ActualProductionTime);
        var planned = Operand(availability, "PlannedOperatingTime", MetricInputFactUnits.Seconds, MetricInputKeys.PlannedOperatingTime);
        var performanceActual = Operand(performance, "ActualProductionTime", MetricInputFactUnits.Seconds, MetricInputKeys.ActualProductionTime);
        var ideal = Operand(performance, "IdealProductionDuration", MetricInputFactUnits.Seconds, MetricInputKeys.ProductionReferenceTime);
        var good = Operand(quality, "GoodQuantity", MetricInputFactUnits.Count, MetricInputKeys.GoodQuantity);
        var total = Operand(quality, "TotalQuantity", MetricInputFactUnits.Count, MetricInputKeys.ProducedQuantity);
        if (actual is null || planned is null || ideal is null || good is null || total is null ||
            actual != performanceActual || actual < 0 || planned < actual || ideal < 0 ||
            good < 0 || total < good)
            return null;
        var operands = new AggregateOeeOperands(actual.Value, planned.Value, ideal.Value, good.Value, total.Value);
        if (availability.Status == OperationalMetricEvaluationStatus.Calculated &&
            performance.Status == OperationalMetricEvaluationStatus.Calculated &&
            quality.Status == OperationalMetricEvaluationStatus.Calculated &&
            oee.Status == OperationalMetricEvaluationStatus.Calculated)
            return !requireExactDependencies || (operands.PlannedOperatingTime > 0 &&
                operands.ActualProductionTime > 0 && operands.TotalQuantity > 0 &&
                HasMatchingDependencies(oee, availability, performance, quality)) ? operands : null;

        // An explicitly evidenced zero-production shift can contribute its planned/running
        // durations and zero quantities to a larger weighted period even though its own
        // quality (and possibly performance) ratio is undefined. Never infer a zero from
        // a missing metric, and do not reinterpret a zero planned-time shift as scheduled.
        return IsQualifiedZeroProduction(operands, availability, performance, quality, oee) ? operands : null;
    }

    private static bool IsQualifiedZeroProduction(AggregateOeeOperands operands,
        OperationalMetricReportDetail availability, OperationalMetricReportDetail performance,
        OperationalMetricReportDetail quality, OperationalMetricReportDetail oee)
    {
        if (operands.PlannedOperatingTime <= 0 || operands.TotalQuantity != 0 ||
            operands.GoodQuantity != 0 || operands.IdealProductionDuration != 0 ||
            availability.Status != OperationalMetricEvaluationStatus.Calculated ||
            availability.Value != Math.Round(operands.ActualProductionTime / operands.PlannedOperatingTime, 8, MidpointRounding.ToEven) ||
            !IsZeroDenominator(quality, "TotalQuantity"))
            return false;

        var noRunning = operands.ActualProductionTime == 0;
        if (noRunning ? !IsZeroDenominator(performance, "ActualProductionTime") :
            performance.Status != OperationalMetricEvaluationStatus.Calculated || performance.Value != 0)
            return false;

        return oee.Status == OperationalMetricEvaluationStatus.Unavailable && oee.Value is null &&
            oee.ReasonCode == OperationalMetricEvaluationReasonCode.DependencyUnavailable &&
            oee.ReasonOperandName == (noRunning ? "Performance" : "Quality") &&
            HasMatchingDependencies(oee, availability, performance, quality);
    }

    private static bool HasMatchingDependencies(OperationalMetricReportDetail oee,
        OperationalMetricReportDetail availability, OperationalMetricReportDetail performance, OperationalMetricReportDetail quality) =>
        oee.DependencyEvidence.Count == 3 &&
        MatchesDependency(oee, "Availability", availability) &&
        MatchesDependency(oee, "Performance", performance) &&
        MatchesDependency(oee, "Quality", quality);

    private static bool IsZeroDenominator(OperationalMetricReportDetail detail, string denominator) =>
        detail.Status == OperationalMetricEvaluationStatus.Unavailable && detail.Value is null &&
        detail.ReasonCode == OperationalMetricEvaluationReasonCode.ZeroDenominator && detail.ReasonOperandName == denominator;

    private static bool MatchesDependency(OperationalMetricReportDetail oee, string name, OperationalMetricReportDetail detail)
    {
        var dependency = oee.DependencyEvidence.SingleOrDefault(x => x.OperandName == name)?.Projection;
        return dependency is not null && dependency.ProcessorId == detail.ProcessorId &&
            dependency.Key == detail.Key && dependency.SourceRevision == detail.SourceRevision &&
            dependency.Status == detail.Status && dependency.Value == detail.Value && dependency.Unit == detail.Unit &&
            dependency.ReasonCode == detail.ReasonCode && dependency.ReasonOperandName == detail.ReasonOperandName &&
            dependency.OperandEvidence.ToHashSet().SetEquals(detail.OperandEvidence);
    }
}
