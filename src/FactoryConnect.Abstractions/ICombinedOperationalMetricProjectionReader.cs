namespace FactoryConnect.Abstractions;

/// <summary>Optional capability for materializing summaries and selected details in one stable read.</summary>
public interface ICombinedOperationalMetricProjectionReader
{
    ValueTask<(IReadOnlyList<OperationalMetricProjectionSummary> Summaries,
        IReadOnlyList<OperationalMetricProjection> Details)> ReadPeriodsWithDetailsAsync(
        OperationalMetricProjectionProcessorId processorId, MachineId machineId,
        IReadOnlyList<OperationalMetricPeriodId> periodIds,
        OperationalMetricEvaluationContextKey contextKey,
        OperationalMetricDefinitionId detailDefinitionId, CancellationToken cancellationToken);
}
