using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Opt-in selected publication claims for aggregate qualification only.</summary>
public sealed class SqlServerAggregateOeePublishedEvidenceReader(string connectionString) : IAggregateOeePublishedEvidenceReader, IAggregateOeePublishedSummaryReader
{
    public bool CanRead(OperationalMetricProjectionProcessorId processorId) =>
        SqlContainmentVerifiedRead.IsContainmentIdentity(processorId);

    public async ValueTask<IReadOnlyList<AggregateOeeMetricEvidence>> ReadAsync(
        OperationalMetricProjectionProcessorId processorId,
        IReadOnlyList<OperationalMetricEvaluationKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanRead(processorId)) throw new InvalidOperationException("Published aggregate evidence requires a containment processor.");
        if (keys.Count == 0) return [];
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(connection, processorId,
            async (c, transaction, token) =>
            {
                using var timing = OperationalMetricReportingDiagnostics.Source.StartActivity("reporting.aggregate.candidate.read");
                timing?.SetTag("processor.id", processorId.Value);
                var payloads = await SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(c, transaction, processorId, keys, token);
                var details = SqlContainmentVerifiedRead.MaterializePublishedCandidateDetails(processorId, payloads, token);
                var evidence = details.Select(detail => SqlContainmentVerifiedRead.ToAggregateEvidence(detail.Evidence)).ToArray();
                timing?.SetTag("input.count", evidence.Length);
                timing?.SetTag("stage.completed", true);
                return (IReadOnlyList<AggregateOeeMetricEvidence>)evidence;
            }, cancellationToken);
    }
    public async ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadAsync(
        OperationalMetricProjectionProcessorId processorId, MachineId machineId,
        IReadOnlyList<OperationalMetricPeriodId> periods, OperationalMetricEvaluationContextKey contextKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(periods);
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanRead(processorId) || processorId != AvailabilityContainmentV1.ProjectionProcessorId(machineId) ||
            contextKey != OperationalMetricEvaluationContextKey.Unpartitioned ||
            periods.Any(period => period is not OperationalMetricPeriodId.Shift))
            throw new InvalidOperationException("Published aggregate summaries require exact unpartitioned containment shifts.");
        if (periods.Count == 0) return [];
        OperationalMetricDefinitionId[] definitions =
        [
            BuiltInOperationalMetricDefinitions.AvailabilityId, BuiltInOperationalMetricDefinitions.UtilizationId,
            BuiltInOperationalMetricDefinitions.PerformanceId, BuiltInOperationalMetricDefinitions.QualityId,
            BuiltInOperationalMetricDefinitions.OeeId
        ];
        var keys = periods.Distinct().SelectMany(period => definitions.Select(definition =>
            new OperationalMetricEvaluationKey(machineId, period, definition, contextKey))).ToArray();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(connection, processorId,
            async (c, transaction, token) =>
            {
                using var timing = OperationalMetricReportingDiagnostics.Source.StartActivity("reporting.aggregate.candidate.summaries");
                timing?.SetTag("processor.id", processorId.Value);
                var payloads = await SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(c, transaction, processorId, keys, token);
                var summaries = SqlContainmentVerifiedRead.MaterializePublishedCandidateSummaries(processorId, payloads, token);
                timing?.SetTag("input.count", summaries.Count);
                timing?.SetTag("stage.completed", true);
                return summaries;
            }, cancellationToken);
    }
}
