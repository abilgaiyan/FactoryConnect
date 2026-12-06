using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Read-only composition for a caller-qualified shift calendar and activity frontier.
/// The caller must establish their identity with the metric publication revision before invoking.</summary>
public sealed class SqlServerShiftDowntimeEvidenceReader(
    string connectionString, AvailabilityLossEvidenceReader availability)
{
    public async Task<DowntimeReconciliationResult?> ReadAsync(
        ShiftOperationalMetricReport report, ObservationStreamId stream,
        ObservationProcessorId processor, ObservationPosition evaluatedThrough,
        IReadOnlyList<PlannedProductionInterval> planned,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(planned);
        if (report.MachineId != stream.MachineId ||
            report.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned)
            return null;
        var shift = report.ShiftOccurrenceId;
        var published = await availability.ReadAsync(report,cancellationToken);
        if (published is null) return null;
        var approved = await new SqlServerApprovedDowntimeEvidenceReader(connectionString)
            .ReadAsync(report.MachineId.Value,shift.StartsAtUtc,shift.EndsAtUtc,cancellationToken);
        var activity = await new DowntimeActivityEvidenceLoader(
            new SqlServerProductionContextActivityReader(connectionString,processor))
            .ReadAsync(stream,processor,evaluatedThrough,shift.StartsAtUtc,shift.EndsAtUtc,cancellationToken);
        if (activity is null) return null;
        var candidates = approved.Select(x => new ApprovedDowntimeCandidate(
            x.ExplanationId,x.DecisionId,x.MachineId,x.StateProcessorId,x.ObservationPosition,
            x.StartsAtUtc,x.EndsAtUtc,x.ReasonCode)).ToArray();
        return ShiftDowntimeReconciliation.Calculate(report.MachineId.Value,stream,processor,
            evaluatedThrough,shift.StartsAtUtc,shift.EndsAtUtc,planned,activity,candidates,published);
    }
}
