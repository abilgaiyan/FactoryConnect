using FactoryConnect.Abstractions;
using FactoryConnect.Core;
using FactoryConnect.Core.Metrics;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>
/// Reuses validated source inputs and their validated aggregate contribution set within one
/// caller-owned Serializable transaction and exact aggregation revision.
/// Callers must not write source facts, contribution membership or aggregation revisions in this scope.
/// Verified identical result envelopes can be reused within a reporting transaction. Reference-time reuse requires an explicit reporting-only scope.
/// </summary>
internal sealed class SqlContainmentHistoricalReadScope
{
    private readonly SqlConnection _connection;
    private readonly SqlTransaction _transaction;
    private readonly EvidenceCache _inputs;
    // Reuse exact-cut aggregate lookups across independent result roots in this transaction.
    // Each first lookup still executes the original SingleOrDefault integrity check.
    private readonly Dictionary<(MetricAggregationCheckpoint Cut, object MachineId, OperationalMetricPeriodId Period, object AggregateKey), MetricAggregateValue?> _aggregateLookups = [];

    internal SqlContainmentHistoricalReadScope(SqlConnection connection, SqlTransaction transaction,
        SqlContainmentReportingReferenceTimeScope? reportingReferenceTime = null)
    {
        SqlContainmentHistoricalContributionReader.RequireStableTransaction(connection, transaction);
        ReportingReferenceTime = reportingReferenceTime;
        _connection = connection;
        _transaction = transaction;
        var prefix = reportingReferenceTime is null ? null : new ReportingPrefix(connection, transaction);
        _inputs = new EvidenceCache((cut, token) => prefix is null
            ? SqlContainmentHistoricalContributionReader.ReadValidatedAsync(connection, transaction, cut, token)
            : prefix.LoadAsync(cut, token));
    }

    internal SqlContainmentReportingReferenceTimeScope? ReportingReferenceTime { get; }
    internal int RootReconstructionInvocations { get; private set; }
    internal int AggregateLookupCacheHits { get; private set; }
    internal int AggregateLookupCacheMisses { get; private set; }
    internal int VerifiedResultCacheHits { get; private set; }
    internal int VerifiedResultCacheMisses { get; private set; }
    internal int UniqueVerifiedResultEnvelopes => _verifiedResults.Count;
    private readonly Dictionary<string, (ContainmentResultDocument Document, OperationalMetricProjection Projection)> _verifiedResults = new(StringComparer.Ordinal);

    internal async Task<(ContainmentResultDocument Document, OperationalMetricProjection Projection)> VerifyReportingResultAsync(
        SqlConnection connection, SqlTransaction transaction, ReadOnlyMemory<byte> envelope,
        CancellationToken cancellationToken)
    {
        RequireOwner(connection, transaction);
        cancellationToken.ThrowIfCancellationRequested();
        if (ReportingReferenceTime is null)
            return await SqlContainmentHistoricalResultValidator.VerifyProjectionAsync(
                connection, transaction, envelope, cancellationToken, this);

        // The complete canonical envelope is the key: a changed claim cannot reuse verification.
        // RequireOwner and cancellation are checked even on hits.
        var key = Convert.ToHexString(envelope.Span);
        if (_verifiedResults.TryGetValue(key, out var verified))
        {
            VerifiedResultCacheHits++;
            return verified;
        }
        verified = await SqlContainmentHistoricalResultValidator.VerifyProjectionAsync(
            connection, transaction, envelope, cancellationToken, this);
        cancellationToken.ThrowIfCancellationRequested();
        _verifiedResults.Add(key, verified);
        VerifiedResultCacheMisses++;
        return verified;
    }

    internal MetricAggregateValue? GetOrAddAggregate(
        MetricAggregationCheckpoint cut, object machineId, OperationalMetricPeriodId period,
        object aggregateKey, Func<MetricAggregateValue?> resolve, CancellationToken cancellationToken)
    {
        RequireOwner(_connection, _transaction);
        cancellationToken.ThrowIfCancellationRequested();
        var key = (cut, machineId, period, aggregateKey);
        if (_aggregateLookups.TryGetValue(key, out var cached))
        {
            AggregateLookupCacheHits++;
            return cached;
        }
        var value = resolve();
        cancellationToken.ThrowIfCancellationRequested();
        _aggregateLookups.Add(key, value);
        AggregateLookupCacheMisses++;
        return value;
    }

    internal void RecordRootReconstruction()
    {
        RequireOwner(_connection, _transaction);
        RootReconstructionInvocations++;
    }

    internal void RequireOwner(SqlConnection connection, SqlTransaction transaction)
    {
        if (!ReferenceEquals(connection, _connection) || !ReferenceEquals(transaction, _transaction))
            throw new InvalidOperationException("Historical inputs cannot cross connection or transaction boundaries.");
        // Check on hits too: a completed/disposed transaction must not serve cached evidence.
        SqlContainmentHistoricalContributionReader.RequireStableTransaction(connection, transaction);
    }

    internal async Task<IReadOnlyList<PositionedMetricInputFact>> ReadAsync(MetricAggregationCheckpoint cut,
        CancellationToken cancellationToken) =>
        (await ReadEvidenceAsync(cut, cancellationToken)).Inputs;

    internal async Task<MetricAggregateContributionSet> ReadAggregatesAsync(MetricAggregationCheckpoint cut,
        CancellationToken cancellationToken) =>
        (await ReadEvidenceAsync(cut, cancellationToken)).Aggregates;

    private Task<Evidence> ReadEvidenceAsync(MetricAggregationCheckpoint cut, CancellationToken cancellationToken)
    {
        RequireOwner(_connection, _transaction);
        return _inputs.ReadAsync(cut, cancellationToken);
    }

    internal sealed record Evidence(
        IReadOnlyList<PositionedMetricInputFact> Inputs,
        MetricAggregateContributionSet Aggregates);

    // Only reporting scopes can extend a validated prefix. Never publish mutable accumulator state.
    private sealed class ReportingPrefix(SqlConnection connection, SqlTransaction transaction)
    {
        private MetricAggregationCheckpoint? _last;
        private MetricInputContributionAggregator.OrderedAccumulator? _accumulator;
        private readonly List<PositionedMetricInputFact> _members = [];

        internal async Task<SqlContainmentHistoricalContributionReader.ValidatedHistoricalContributions> LoadAsync(
            MetricAggregationCheckpoint cut, CancellationToken token)
        {
            var previous = _last;
            if (previous is not null && (previous.ProcessorId != cut.ProcessorId ||
                previous.StreamId != cut.StreamId || previous.Position >= cut.Position))
                return await SqlContainmentHistoricalContributionReader.ReadValidatedAsync(connection, transaction, cut, token);
            try
            {
                var delta = await SqlContainmentHistoricalContributionReader.ReadRangeAsync(
                    connection, transaction, cut, previous?.Position.Value ?? 0, token);
                _accumulator ??= new MetricInputContributionAggregator.OrderedAccumulator(cut.StreamId);
                using var timing = OperationalMetricReportingDiagnostics.Source.StartActivity("historical.aggregate");
                foreach (var input in delta)
                {
                    token.ThrowIfCancellationRequested();
                    _accumulator.Append(input);
                    _members.Add(input);
                }
                var aggregates = _accumulator.Complete();
                token.ThrowIfCancellationRequested();
                var result = new SqlContainmentHistoricalContributionReader.ValidatedHistoricalContributions(
                    Array.AsReadOnly(_members.ToArray()), aggregates);
                timing?.SetTag("input.count", delta.Count);
                timing?.SetTag("stage.completed", true);
                _last = cut;
                return result;
            }
            catch (Exception error)
            {
                // A failed append can mutate the accumulator. Discard the entire mutable prefix.
                _last = null;
                _accumulator = null;
                _members.Clear();
                if (error is ArgumentException or InvalidDataException or OverflowException)
                    throw new ContainmentHistoricalIntegrityException("Conflicting historical contribution membership.", error);
                throw;
            }
        }
    }

    // Database-free policy seam. The production loader above always runs the existing SQL reader
    // (binding, exact-revision, membership and fact integrity checks) before a value is accepted.
    internal sealed class EvidenceCache(
        Func<MetricAggregationCheckpoint, CancellationToken,
            Task<SqlContainmentHistoricalContributionReader.ValidatedHistoricalContributions>> load)
    {
        private readonly Dictionary<MetricAggregationCheckpoint, Evidence> _cuts = [];
        private int _reading;

        internal async Task<Evidence> ReadAsync(MetricAggregationCheckpoint cut,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(cut);
            cancellationToken.ThrowIfCancellationRequested();
            // SqlConnection/SqlTransaction are used sequentially. Fail closed instead of permitting
            // overlapping loads or racing a cache hit against a load on the same transaction.
            if (Interlocked.CompareExchange(ref _reading, 1, 0) != 0)
                throw new InvalidOperationException("Historical read scopes require sequential use.");
            try
            {
                if (_cuts.TryGetValue(cut, out var cached)) return cached;
                var validated = await load(cut, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                // Own input membership; aggregates were built from this exact validated membership.
                var frozen = new Evidence(Array.AsReadOnly(validated.Inputs.ToArray()), validated.Aggregates);
                cancellationToken.ThrowIfCancellationRequested();
                _cuts.Add(cut, frozen);
                return frozen;
            }
            finally { Volatile.Write(ref _reading, 0); }
        }
    }
}
