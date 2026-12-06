using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Reads historical facts at the published aggregation revision and derives the
/// activity frontier from their immutable context lineage, not the current checkpoint.</summary>
public sealed class SqlServerHistoricalShiftDowntimeReader(
    string connectionString, AvailabilityLossEvidenceReader availability) : IHistoricalShiftDowntimeReader
{
    public async Task<DowntimeReconciliationResult?> ReadAsync(
        ShiftOperationalMetricReport report, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned ||
            report.SourceRevision.StreamId.MachineId != report.MachineId) return null;
        var published = await availability.ReadAsync(report,cancellationToken);
        if (published is null) return null;
        var shift = report.ShiftOccurrenceId;
        var facts = await new SqlServerMetricAggregationStore(connectionString)
            .ReadShiftDowntimeFactsAsync(report.SourceRevision,shift,cancellationToken);
        var losses = DowntimeDurationFactQualifier.Qualify(facts,report.SourceRevision,shift,published);
        if (losses is null) return null;
        if (facts.Count == 0) return DowntimeReconciliation.Calculate(losses,[],0);
        var contexts = await new SqlServerDowntimeContextLineageReader(connectionString)
            .ReadAsync(facts,cancellationToken);
        if (contexts is null || contexts.Count == 0) return null;
        var stream = contexts[0].SourceStreamId;
        var processor = contexts[0].SourceProcessorId;
        if (stream.MachineId != report.MachineId ||
            contexts.Any(x => x.SourceStreamId != stream || x.SourceProcessorId != processor)) return null;
        var frontier = contexts.OrderByDescending(x => x.SourcePosition.Value).First().SourcePosition;
        var activity = await new DowntimeActivityEvidenceLoader(
            new SqlServerProductionContextActivityReader(connectionString,processor))
            .ReadAsync(stream,processor,frontier,shift.StartsAtUtc,shift.EndsAtUtc,cancellationToken);
        if (activity is null) return null;
        var approved = await new SqlServerApprovedDowntimeEvidenceReader(connectionString)
            .ReadAsync(report.MachineId.Value,shift.StartsAtUtc,shift.EndsAtUtc,cancellationToken);
        var positions = contexts.Select(x => x.SourcePosition.Value).ToHashSet();
        var candidates = approved.Where(x => x.StateProcessorId == processor.Value &&
            x.ObservationPosition > 0 && positions.Contains((ulong)x.ObservationPosition))
            .Select(x => new ApprovedDowntimeCandidate(x.ExplanationId,x.DecisionId,x.MachineId,
                x.StateProcessorId,x.ObservationPosition,x.StartsAtUtc,x.EndsAtUtc,x.ReasonCode)).ToArray();
        return HistoricalShiftDowntimeReconciliation.Calculate(report.SourceRevision,shift,published,
            stream,processor,frontier,facts,contexts,activity,candidates);
    }
}
