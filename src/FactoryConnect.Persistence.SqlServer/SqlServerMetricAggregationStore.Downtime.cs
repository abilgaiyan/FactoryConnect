using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

internal sealed partial class SqlServerMetricAggregationStore
{
    // Reads exact shift occurrences sharing one published aggregation cut.
    // Does not establish integrity of contributions outside the selection.
    internal async Task<IReadOnlyList<IReadOnlyList<PositionedMetricInputFact>>>
        ReadShiftDowntimeFactsManyAsync(
            MetricAggregationCheckpoint revision,
            IReadOnlyList<ShiftOccurrenceId> shifts,
            CancellationToken cancellationToken,
            bool filterDurationInSql = false)
    {
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(shifts);
        cancellationToken.ThrowIfCancellationRequested();

        using var batchSpan = OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.batch");
        batchSpan?.SetTag("shifts.requested", shifts.Count);
        batchSpan?.SetTag("processor.id", revision.ProcessorId.ToString());
        batchSpan?.SetTag("stream", revision.StreamId.ToString());
        batchSpan?.SetTag("revision.position", revision.Position.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (shifts.Count == 0)
            return [];

        var requested = shifts.ToArray();

        foreach (var shift in requested)
            ArgumentNullException.ThrowIfNull(shift);

        await using var connection =
            new SqlConnection(_connectionString);

        await connection.OpenAsync(cancellationToken);

        var processor = await FindProcessorAsync(
            connection,transaction: null,
            revision.ProcessorId,cancellationToken);

        if (processor is null)
            throw HistoricalRevisionUnavailable();

        await ValidateProcessorStreamAsync(
            connection,processor.Value.StreamRowId,
            revision.StreamId,cancellationToken);

        if (!await RevisionExistsAsync(
            connection,transaction: null,
            processor.Value.RowId,revision.Position,
            cancellationToken))
            throw HistoricalRevisionUnavailable();

        var results = new Dictionary<
            ShiftOccurrenceId,
            IReadOnlyList<PositionedMetricInputFact>>();

        foreach (var batch in requested.Distinct().Chunk(128))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var inputs = await ReadHistoricalContributionsAsync(
                connection,
                processor.Value.RowId,
                processor.Value.StreamRowId,
                revision.Position,
                cancellationToken,
                exactShifts: batch,
                plannedDurationOnly: filterDurationInSql);

            var byShift = inputs.Where(x =>
                x.Fact.MachineId == revision.StreamId.MachineId &&
                x.Fact.IsPlannedProductionTime == true &&
                x.Fact.Key is
                    MetricInputFactKeys.PlannedProductionDuration or
                    MetricInputFactKeys.RunningDuration or
                    MetricInputFactKeys.IdleDuration or
                    MetricInputFactKeys.StoppedDuration or
                    MetricInputFactKeys.AlarmDuration or
                    MetricInputFactKeys.OfflineDuration)
                .ToLookup(x => x.ShiftOccurrenceId);

            foreach (var shift in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();

                results.Add(shift,byShift[shift].ToArray());
            }
        }

        return requested.Select(shift => results[shift]).ToArray();
    }

    internal async Task<IReadOnlyList<PositionedMetricInputFact>> ReadShiftDowntimeFactsAsync(
        MetricAggregationCheckpoint revision, ShiftOccurrenceId shift,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(shift);
        var results = await ReadShiftDowntimeFactsManyAsync(
            revision, [shift], cancellationToken, filterDurationInSql: true);
        return results[0];
    }
}
