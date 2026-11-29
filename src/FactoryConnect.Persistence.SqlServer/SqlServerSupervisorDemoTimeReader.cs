using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record SupervisorDemoTimeOperands(decimal? ActualProductionSeconds, decimal? PlannedOperatingSeconds);

public sealed class SqlServerSupervisorDemoTimeReader(string connectionString)
{
    public async Task<SupervisorDemoTimeOperands> ReadAsync(OperationalMetricEvaluationKey key,
        MetricAggregationProcessorId processor, MetricAggregationCheckpoint revision, CancellationToken cancellationToken)
    {
            var store = new SqlServerMetricAggregationStore(connectionString);
            var operands = BuiltInOperationalMetricDefinitions.All.Single(d => d.Id == BuiltInOperationalMetricDefinitions.AvailabilityId).Operands;
            var snapshot = await store.ReadAtRevisionAsync(new OperationalMetricComponentSnapshotRequest(key, processor, operands,
                includeAvailabilityScopeConflictEvidence: true), revision, cancellationToken);
            var apt = snapshot.Components.SingleOrDefault(c => c.SourceIdentity.ComponentKey == MetricInputFactKeys.RunningDuration);
            var pot = snapshot.Components.SingleOrDefault(c => c.SourceIdentity.ComponentKey == MetricInputFactKeys.PlannedProductionDuration);
            var valid = snapshot.Revision == revision && snapshot.AvailabilityScopeConflictEvidence is null &&
                apt is not null && pot is not null && apt.Aggregate.Value >= 0 && pot.Aggregate.Value > 0 &&
                apt.Aggregate.Value <= pot.Aggregate.Value &&
                apt.Aggregate.Unit == MetricInputFactUnits.Seconds && pot.Aggregate.Unit == MetricInputFactUnits.Seconds;
        return new SupervisorDemoTimeOperands(valid ? apt!.Aggregate.Value : null, valid ? pot!.Aggregate.Value : null);
    }
}
