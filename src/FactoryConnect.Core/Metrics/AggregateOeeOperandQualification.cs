using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Operand claims for qualification, not independent historical verification proof.</summary>
public sealed record AggregateOeeMetricEvidence(
    OperationalMetricProjectionProcessorId ProcessorId,
    OperationalMetricEvaluationKey Key,
    MetricAggregationCheckpoint SourceRevision,
    OperationalMetricEvaluationStatus Status,
    decimal? Value,
    string Unit,
    OperationalMetricEvaluationReasonCode? ReasonCode,
    string? ReasonOperandName,
    IReadOnlyList<OperationalMetricComponentProjectionEvidence> OperandEvidence,
    IReadOnlyList<AggregateOeeDependencyEvidence> DependencyEvidence)
{
    internal static AggregateOeeMetricEvidence FromDetail(OperationalMetricReportDetail detail) =>
        new(detail.ProcessorId, detail.Key, detail.SourceRevision, detail.Status, detail.Value,
            detail.Unit, detail.ReasonCode, detail.ReasonOperandName, detail.OperandEvidence,
            detail.DependencyEvidence.Select(d => new AggregateOeeDependencyEvidence(d.OperandName,
                new AggregateOeeMetricEvidence(d.Projection.ProcessorId, d.Projection.Key,
                    d.Projection.SourceRevision, d.Projection.Status, d.Projection.Value,
                    d.Projection.Unit, d.Projection.ReasonCode, d.Projection.ReasonOperandName,
                    d.Projection.OperandEvidence, []))).ToArray());
}

public sealed record AggregateOeeDependencyEvidence(string OperandName, AggregateOeeMetricEvidence Result);

/// <summary>Shared business qualification. Callers must establish evidence provenance and roster coverage.</summary>
public static class AggregateOeeOperandQualification
{
    internal static bool IsEligible(OperationalMetricReportItem? summary, OperationalMetricDefinitionId id) =>
        summary is not null && (summary.Status == OperationalMetricEvaluationStatus.Calculated ||
            (summary.Status == OperationalMetricEvaluationStatus.Unavailable && summary.Value is null &&
                (id == BuiltInOperationalMetricDefinitions.OeeId
                    ? summary.ReasonCode == OperationalMetricEvaluationReasonCode.DependencyUnavailable
                    : id != BuiltInOperationalMetricDefinitions.AvailabilityId &&
                      summary.ReasonCode == OperationalMetricEvaluationReasonCode.ZeroDenominator)));

    public static AggregateOeeOperands? Materialize(ShiftOperationalMetricReport report,
        IReadOnlyDictionary<OperationalMetricEvaluationKey, AggregateOeeMetricEvidence> details, bool requireExactDependencies)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(details);
        if (report.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned) return null;
        var period = new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId);
        AggregateOeeMetricEvidence? Read(OperationalMetricDefinitionId id)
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
        static decimal? Operand(AggregateOeeMetricEvidence detail, string name, string unit, string componentKey)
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
        AggregateOeeMetricEvidence availability, AggregateOeeMetricEvidence performance,
        AggregateOeeMetricEvidence quality, AggregateOeeMetricEvidence oee)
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

    private static bool HasMatchingDependencies(AggregateOeeMetricEvidence oee,
        AggregateOeeMetricEvidence availability, AggregateOeeMetricEvidence performance, AggregateOeeMetricEvidence quality) =>
        oee.DependencyEvidence.Count == 3 &&
        MatchesDependency(oee, "Availability", availability) &&
        MatchesDependency(oee, "Performance", performance) &&
        MatchesDependency(oee, "Quality", quality);

    private static bool IsZeroDenominator(AggregateOeeMetricEvidence detail, string denominator) =>
        detail.Status == OperationalMetricEvaluationStatus.Unavailable && detail.Value is null &&
        detail.ReasonCode == OperationalMetricEvaluationReasonCode.ZeroDenominator && detail.ReasonOperandName == denominator;

    private static bool MatchesDependency(AggregateOeeMetricEvidence oee, string name, AggregateOeeMetricEvidence detail)
    {
        var dependency = oee.DependencyEvidence.SingleOrDefault(x => x.OperandName == name)?.Result;
        return dependency is not null && dependency.ProcessorId == detail.ProcessorId &&
            dependency.Key == detail.Key && dependency.SourceRevision == detail.SourceRevision &&
            dependency.Status == detail.Status && dependency.Value == detail.Value && dependency.Unit == detail.Unit &&
            dependency.ReasonCode == detail.ReasonCode && dependency.ReasonOperandName == detail.ReasonOperandName &&
            dependency.OperandEvidence.ToHashSet().SetEquals(detail.OperandEvidence);
    }
}
