using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Exact selected downtime publication claims with independently persisted status.
/// The stable transaction protects current membership and status as one observation.</summary>
internal sealed class SqlServerDowntimePublishedCandidateReader(string connectionString) : IDowntimePublishedCandidateReader
{
    public bool CanRead(OperationalMetricProjectionProcessorId processorId) =>
        SqlContainmentVerifiedRead.IsContainmentIdentity(processorId);

    public async ValueTask<IReadOnlyList<DowntimePublishedCandidate>> ReadAsync(
        OperationalMetricProjectionProcessorId processorId, MachineId machineId,
        IReadOnlyList<OperationalMetricPeriodId> periods, OperationalMetricEvaluationContextKey contextKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(periods);
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanRead(processorId) || processorId != AvailabilityContainmentV1.ProjectionProcessorId(machineId) ||
            contextKey != OperationalMetricEvaluationContextKey.Unpartitioned ||
            periods.Any(period => period is not OperationalMetricPeriodId.Shift))
            throw new InvalidOperationException("Published downtime evidence requires exact unpartitioned containment shifts.");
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
                using var timing = OperationalMetricReportingDiagnostics.Source.StartActivity("downtime.candidate.status.read");
                timing?.SetTag("processor.id", processorId.Value);
                var candidates = await SqlContainmentVerifiedRead.ReadStatusAwarePublishedCandidatesAsync(
                    c, transaction, processorId, keys, token);
                var output = candidates.Select(candidate => new DowntimePublishedCandidate(
                    candidate.Detail.Summary, SqlContainmentVerifiedRead.ToAggregateEvidence(candidate.Detail.Evidence),
                    candidate.VerificationStatus)).ToArray();
                timing?.SetTag("input.count", output.Length);
                timing?.SetTag("stage.completed", true);
                return (IReadOnlyList<DowntimePublishedCandidate>)output;
            }, cancellationToken);
    }
}
