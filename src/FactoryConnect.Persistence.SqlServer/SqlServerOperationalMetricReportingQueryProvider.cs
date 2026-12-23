using System.Collections.ObjectModel;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

internal sealed class SqlServerOperationalMetricReportingQueryProvider :
    IOperationalMetricReportingQueryProvider
{
    private readonly SqlServerOperationalMetricProjectionSummaryReader _summaryReader;
    private readonly SqlServerOperationalMetricProjectionSourceBindingReader _sourceBindingReader;

    private readonly string _connectionString;
    private readonly bool _shadow;
    private readonly bool _publishedCandidate;

    public SqlServerOperationalMetricReportingQueryProvider(string connectionString, bool shadow = false, bool publishedCandidate = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        if (shadow && publishedCandidate)
        {
            throw new ArgumentException("Reporting shadow and published candidate modes are mutually exclusive.", nameof(publishedCandidate));
        }

        _shadow = shadow;
        _publishedCandidate = publishedCandidate;
        _summaryReader = new SqlServerOperationalMetricProjectionSummaryReader(connectionString);
        _sourceBindingReader = new SqlServerOperationalMetricProjectionSourceBindingReader(connectionString);
    }

    public async ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadWindowAsync(
        OperationalMetricReportQuery query,
        OperationalMetricEvaluationKey? startAfter,
        int maximumCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumCount, 1);
        cancellationToken.ThrowIfCancellationRequested();

        var comparer = OperationalMetricReportOrdering.GetEvaluationKeyComparer(query.Order);
        var combined = new List<OperationalMetricProjectionSummary>();

        foreach (var source in query.Sources.Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var binding = await _sourceBindingReader.ReadAsync(
                source.ProcessorId,
                cancellationToken);
            if (binding is not null && binding.StreamId.MachineId != source.MachineId)
            {
                throw new InvalidOperationException(
                    $"Operational metric reporting source binding for processor '{source.ProcessorId}' does not match requested machine '{source.MachineId}'.");
            }

            var currentPublication = (_shadow || _publishedCandidate) && SqlContainmentVerifiedRead.IsContainmentIdentity(source.ProcessorId)
                ? await ReadSelectedPublicationAsync(query, source, cancellationToken)
                : await _summaryReader.ReadCurrentPublicationSummariesAsync(source.ProcessorId, cancellationToken);
            combined.AddRange(currentPublication);
        }

        var window = combined
            .Where(summary => OperationalMetricReportQuerySemantics.Matches(query, summary))
            .Where(summary => startAfter is null || comparer.Compare(summary.Key, startAfter) > 0)
            .OrderBy(static summary => summary.Key, comparer)
            .Take(maximumCount)
            .ToArray();

        return new ReadOnlyCollection<OperationalMetricProjectionSummary>(window);
    }
    private async Task<IReadOnlyList<OperationalMetricProjectionSummary>> ReadSelectedPublicationAsync(
        OperationalMetricReportQuery query, OperationalMetricReportingSource source, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(connection, source.ProcessorId,
            async (c, transaction, token) =>
            {
                var authoritative = _shadow
                    ? await SqlServerOperationalMetricProjectionSummaryReader.ReadSummariesAsync(
                        c, transaction, source.ProcessorId, false, token)
                    : null;
                using var timing = OperationalMetricReportingDiagnostics.Source.StartActivity(
                    _shadow ? "reporting.shadow.compare" : "reporting.candidate.read");
                var payloads = query switch
                {
                    ProductionDayOperationalMetricReportQuery day => await SqlContainmentVerifiedRead.ReadPublishedDayWindowAsync(
                        c, transaction, source.ProcessorId, day.FromInclusive, day.ToExclusive, token),
                    ShiftOperationalMetricReportQuery shift => await SqlContainmentVerifiedRead.ReadPublishedShiftWindowAsync(
                        c, transaction, source.ProcessorId, shift.StartsAtOrAfterUtc, shift.StartsBeforeUtc, token),
                    _ => throw new ArgumentOutOfRangeException(nameof(query)),
                };
                var candidates = SqlContainmentVerifiedRead.MaterializePublishedCandidateSummaries(source.ProcessorId, payloads, token);
                if (authoritative is null)
                {
                    candidates = await SqlContainmentVerifiedRead.BindWindowVerificationStatusesAsync(
                        c, transaction, source.ProcessorId, candidates, token);
                    timing?.SetTag("input.count", candidates.Count);
                    timing?.SetTag("stage.completed", true);
                    return candidates;
                }

                var expected = authoritative.Where(summary => OperationalMetricReportQuerySemantics.Matches(query, summary)).ToDictionary(summary => summary.Key);
                var actual = candidates.Where(summary => OperationalMetricReportQuerySemantics.Matches(query, summary)).ToDictionary(summary => summary.Key);
                if (expected.Count != actual.Count || expected.Any(pair =>
                    !actual.TryGetValue(pair.Key, out var candidate) || !Equals(pair.Value, candidate)))
                    throw new InvalidOperationException("Reporting shadow candidate differs from authoritative publication.");
                timing?.SetTag("input.count", actual.Count);
                timing?.SetTag("stage.completed", true);
                return authoritative;
            }, cancellationToken);
    }
}
