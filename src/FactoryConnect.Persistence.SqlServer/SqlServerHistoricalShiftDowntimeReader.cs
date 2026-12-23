using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Reads historical facts at the published aggregation revision and derives the
/// activity frontier from their immutable context lineage, not the current checkpoint.</summary>
public sealed class SqlServerHistoricalShiftDowntimeReader(
    string connectionString, AvailabilityLossEvidenceReader availability,
    bool targetedActivity = false) : ICombinedHistoricalShiftDowntimeReader
{
    public async Task<DowntimeReconciliationResult?> ReadAsync(
        ShiftOperationalMetricReport report, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsEligible(report)) return null;
        AvailabilityLossOperands? published;
        using (OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.availability"))
        {
            published = await availability.ReadAsync(report, cancellationToken).ConfigureAwait(false);
        }
        return await ReconcileAsync(report, published, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DowntimeReconciliationResult?>> ReadManyAsync(
        IReadOnlyList<ShiftOperationalMetricReport?> reports, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        cancellationToken.ThrowIfCancellationRequested();
        var eligible = reports.Select(report => report is not null && IsEligible(report) ? report : null).ToArray();
        IReadOnlyList<AvailabilityLossOperands?> published;
        using (OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.availability.batch"))
        {
            published = await availability.ReadManyAsync(eligible, cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (published.Count != eligible.Length)
            throw new InvalidDataException("Historical availability batch result count mismatch.");
        var results = new DowntimeReconciliationResult?[eligible.Length];
        for (var i = 0; i < eligible.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (eligible[i] is { } report)
                results[i] = await ReconcileAsync(report, published[i], cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return results;
    }

    public async Task<IReadOnlyList<DowntimeReconciliationResult?>> ReadWithAvailabilityAsync(
        IReadOnlyList<ShiftOperationalMetricReport?> reports,
        IReadOnlyList<AvailabilityLossOperands?> availability, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(availability);
        cancellationToken.ThrowIfCancellationRequested();
        if (reports.Count != availability.Count)
            throw new InvalidDataException("Combined historical availability batch result count mismatch.");
        var results = new DowntimeReconciliationResult?[reports.Count];
        for (var i = 0; i < reports.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reports[i] is { } report && IsEligible(report))
                results[i] = await ReconcileAsync(report, availability[i], cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return results;
    }

    private static bool IsEligible(ShiftOperationalMetricReport report) =>
        report.ContextKey == OperationalMetricEvaluationContextKey.Unpartitioned &&
        report.SourceRevision.StreamId.MachineId == report.MachineId;

    private async Task<DowntimeReconciliationResult?> ReconcileAsync(
        ShiftOperationalMetricReport report, AvailabilityLossOperands? published, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var shiftSpan = OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.shift");
        shiftSpan?.SetTag("machine", report.MachineId.ToString());
        shiftSpan?.SetTag("processor.id", report.SourceRevision.ProcessorId.ToString());
        shiftSpan?.SetTag("stream", report.SourceRevision.StreamId.ToString());
        shiftSpan?.SetTag("revision.position", report.SourceRevision.Position.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        shiftSpan?.SetTag("shift", report.ShiftOccurrenceId.ToString());
        if (published is null) return null;
        var shift = report.ShiftOccurrenceId;
        IReadOnlyList<PositionedMetricInputFact> facts;
        using (OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.facts"))
        {
            facts = await new SqlServerMetricAggregationStore(connectionString)
                .ReadShiftDowntimeFactsAsync(report.SourceRevision,shift,cancellationToken);
        }
        shiftSpan?.SetTag("facts.returned", facts.Count);
        using var qualifySpan = OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.qualify");
        var losses = DowntimeDurationFactQualifier.Qualify(facts,report.SourceRevision,shift,published);
        qualifySpan?.Stop();
        if (losses is null) return null;
        if (facts.Count == 0) return DowntimeReconciliation.Calculate(losses,[],0);
        IReadOnlyList<ContextualizedActivityInterval>? contexts;
        using (OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.contexts"))
        {
            contexts = await new SqlServerDowntimeContextLineageReader(connectionString)
                .ReadAsync(facts,cancellationToken);
        }
        if (contexts is null || contexts.Count == 0) return null;
        var stream = contexts[0].SourceStreamId;
        var processor = contexts[0].SourceProcessorId;
        if (stream.MachineId != report.MachineId ||
            contexts.Any(x => x.SourceStreamId != stream || x.SourceProcessorId != processor)) return null;
        var frontier = contexts.OrderByDescending(x => x.SourcePosition.Value).First().SourcePosition;
        var activityReader = new SqlServerProductionContextActivityReader(
            connectionString,processor);

        IReadOnlyList<DurableMachineActivityPeriod>? activity;

        if (targetedActivity)
        {
            const int maximumSelectedPositions = 100000;

            var requiredPositions = contexts
                .Select(x => x.SourcePosition)
                .Distinct()
                .OrderBy(x => x.Value)
                .ToArray();

            if (requiredPositions.Length == 0 ||
                requiredPositions.Length > maximumSelectedPositions ||
                requiredPositions.Any(x => x.Value == 0 || x > frontier))
                return null;

            activity = await activityReader.ReadExactPositionsAsync(
                stream,requiredPositions,cancellationToken);

            if (activity is null ||
                activity.Count != requiredPositions.Length ||
                !activity.Select(x => x.Position).SequenceEqual(requiredPositions) ||
                activity.Any(x =>
                    x.StreamId != stream ||
                    x.ProcessorId != processor ||
                    x.Period.MachineId != report.MachineId ||
                    x.Position > frontier ||
                    x.Period.EndedAt <= x.Period.StartedAt ||
                    x.Period.StartedAt >= shift.EndsAtUtc ||
                    x.Period.EndedAt <= shift.StartsAtUtc))
                return null;
        }
        else
        {
            using (OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.activity.legacy"))
            {
                activity = await new DowntimeActivityEvidenceLoader(activityReader)
                    .ReadAsync(stream,processor,frontier,
                        shift.StartsAtUtc,shift.EndsAtUtc,cancellationToken);
            }
        }
        if (activity is null) return null;
        shiftSpan?.SetTag("contexts.returned", contexts.Count);
        shiftSpan?.SetTag("activity.returned", activity.Count);
        using var approvedSpan = OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.approved");
        var approved = await new SqlServerApprovedDowntimeEvidenceReader(connectionString)
            .ReadAsync(report.MachineId.Value,shift.StartsAtUtc,shift.EndsAtUtc,cancellationToken);
        approvedSpan?.Stop();
        using var reconcileSpan = OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.reconcile");
        var positions = contexts.Select(x => x.SourcePosition.Value).ToHashSet();
        var candidates = approved.Where(x => x.StateProcessorId == processor.Value &&
            x.ObservationPosition > 0 && positions.Contains((ulong)x.ObservationPosition))
            .Select(x => new ApprovedDowntimeCandidate(x.ExplanationId,x.DecisionId,x.MachineId,
                x.StateProcessorId,x.ObservationPosition,x.StartsAtUtc,x.EndsAtUtc,x.ReasonCode)).ToArray();
        return HistoricalShiftDowntimeReconciliation.Calculate(report.SourceRevision,shift,published,
            stream,processor,frontier,facts,contexts,activity,candidates);
    }
}
