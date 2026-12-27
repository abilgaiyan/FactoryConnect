using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Selected only inside the production-day shift page reader.</summary>
internal sealed class SqlServerPublishedShiftReportReader(
    IProductionDayShiftOperationalMetricReader strict,
    IMachineShiftOccurrenceRosterStore roster,
    IOperationalMetricProjectionQueryReader projections,
    string connectionString) : IProductionDayShiftOperationalMetricReader
{
    private static readonly OperationalMetricDefinitionId[] Definitions =
    [
        BuiltInOperationalMetricDefinitions.AvailabilityId, BuiltInOperationalMetricDefinitions.UtilizationId,
        BuiltInOperationalMetricDefinitions.PerformanceId, BuiltInOperationalMetricDefinitions.QualityId,
        BuiltInOperationalMetricDefinitions.OeeId
    ];

    private readonly ProductionDayShiftOperationalMetricReader _published = new(roster,
        new OperationalMetricReportReader(projections, new ShiftSummaries(connectionString)));

    public ValueTask<IReadOnlyList<ProductionDayShiftOperationalMetricReport>> ReadAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        // Decide once for the entire request. Never retry an integrity failure through another reader.
        if (query.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned ||
            query.Metrics is null || query.Metrics.DefinitionIds.Any(id => !Definitions.Contains(id)) ||
            query.Sources.Any(s => s.Source.ProcessorId != AvailabilityContainmentV1.ProjectionProcessorId(s.Source.MachineId)))
            return strict.ReadAsync(query, cancellationToken);

        return _published.ReadAsync(query, cancellationToken);
    }

    private sealed class ShiftSummaries(string connectionString) : IAggregateOeePublishedSummaryReader
    {
        public bool CanRead(OperationalMetricProjectionProcessorId processorId) =>
            SqlContainmentVerifiedRead.IsContainmentIdentity(processorId);

        public async ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadAsync(
            OperationalMetricProjectionProcessorId processorId, MachineId machineId,
            IReadOnlyList<OperationalMetricPeriodId> periods, OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (contextKey != OperationalMetricEvaluationContextKey.Unpartitioned ||
                periods.Any(period => period is not OperationalMetricPeriodId.Shift))
                throw new InvalidOperationException("Expected exact unpartitioned shifts.");

            // Preserve revision checks across the full built-in set before applying metric/status filters.
            var keys = periods.Distinct().SelectMany(period => Definitions.Select(definition =>
                new OperationalMetricEvaluationKey(machineId, period, definition, contextKey))).ToArray();
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync<IReadOnlyList<OperationalMetricProjectionSummary>>(
                connection, processorId, async (c, transaction, token) =>
                {
                    using var timing = OperationalMetricReportingDiagnostics.Source.StartActivity("reporting.shift.candidate.summaries");
                    timing?.SetTag("processor.id", processorId.Value);
                    var candidates = await SqlContainmentVerifiedRead.ReadStatusAwarePublishedCandidatesAsync(
                        c, transaction, processorId, keys, token).ConfigureAwait(false);
                    var summaries = new List<OperationalMetricProjectionSummary>(candidates.Count);
                    foreach (var candidate in candidates)
                    {
                        token.ThrowIfCancellationRequested();
                        if (candidate.VerificationStatus is not (HistoricalVerificationStatus.Pending or HistoricalVerificationStatus.Verified))
                            throw new ContainmentHistoricalIntegrityException("Shift reporting encountered invalid historical evidence.");
                        summaries.Add(candidate.Detail.Summary with
                        {
                            HistoricalVerification = candidate.VerificationStatus,
                            HistoricalVerificationContract = candidate.Identity.VerificationContract
                        });
                    }
                    timing?.SetTag("input.count", summaries.Count);
                    timing?.SetTag("stage.completed", true);
                    return summaries;
                }, cancellationToken).ConfigureAwait(false);
        }
    }
}
