using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

internal sealed partial class SqlServerMetricAggregationStore
{
    internal async Task<IReadOnlyList<PositionedMetricInputFact>> ReadShiftDowntimeFactsAsync(
        MetricAggregationCheckpoint revision, ShiftOccurrenceId shift,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(shift);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var processor = await FindProcessorAsync(connection, transaction: null,
            revision.ProcessorId,cancellationToken);
        if (processor is null) throw HistoricalRevisionUnavailable();
        await ValidateProcessorStreamAsync(connection,processor.Value.StreamRowId,
            revision.StreamId,cancellationToken);
        if (!await RevisionExistsAsync(connection,transaction: null,processor.Value.RowId,
            revision.Position,cancellationToken))
            throw HistoricalRevisionUnavailable();
        var inputs = await ReadHistoricalContributionsAsync(connection,processor.Value.RowId,
            processor.Value.StreamRowId,revision.Position,cancellationToken,exactShift: shift);
        return inputs.Where(x => x.ShiftOccurrenceId == shift &&
            x.Fact.MachineId == revision.StreamId.MachineId &&
            x.Fact.IsPlannedProductionTime == true &&
            x.Fact.Key is MetricInputFactKeys.PlannedProductionDuration or
                MetricInputFactKeys.RunningDuration or MetricInputFactKeys.IdleDuration or
                MetricInputFactKeys.StoppedDuration or MetricInputFactKeys.AlarmDuration or
                MetricInputFactKeys.OfflineDuration).ToArray();
    }
}
