using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Selected published operand claims, not independently verified historical projections.</summary>
public interface IAggregateOeePublishedEvidenceReader
{
    bool CanRead(OperationalMetricProjectionProcessorId processorId);

    ValueTask<IReadOnlyList<AggregateOeeMetricEvidence>> ReadAsync(
        OperationalMetricProjectionProcessorId processorId,
        IReadOnlyList<OperationalMetricEvaluationKey> keys, CancellationToken cancellationToken);
}

public sealed class AggregateOeeEvidenceReader(IOperationalMetricReportReader reader,
    IAggregateOeePublishedEvidenceReader? publishedEvidence = null)
{
    private static readonly OperationalMetricDefinitionId[] Definitions =
    [
        BuiltInOperationalMetricDefinitions.AvailabilityId, BuiltInOperationalMetricDefinitions.PerformanceId,
        BuiltInOperationalMetricDefinitions.QualityId, BuiltInOperationalMetricDefinitions.OeeId
    ];

    public async ValueTask<AggregateOeeOperands?> ReadAsync(
        ShiftOperationalMetricReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        return (await ReadManyAsync([report], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>One exact-key evidence batch per machine/processor, with an aligned result per occurrence.</summary>
    public async ValueTask<IReadOnlyList<AggregateOeeOperands?>> ReadManyAsync(
        IReadOnlyList<ShiftOperationalMetricReport?> reports, CancellationToken cancellationToken,
        bool requireExactDependencies = false)
    {
        ArgumentNullException.ThrowIfNull(reports);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new AggregateOeeOperands?[reports.Count];
        var groups = reports.Select((report, index) => (Report: report, Index: index))
            .Where(item => item.Report is not null && item.Report.ContextKey == OperationalMetricEvaluationContextKey.Unpartitioned)
            .GroupBy(item => (item.Report!.ProcessorId, item.Report!.MachineId));
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var keys = group.SelectMany(item => Keys(item.Report!)).Distinct().ToArray();
            if (keys.Length == 0) continue;
            var requested = keys.ToHashSet();
            IReadOnlyList<AggregateOeeMetricEvidence> details;
            if (publishedEvidence is not null && publishedEvidence.CanRead(group.Key.ProcessorId))
                details = await publishedEvidence.ReadAsync(group.Key.ProcessorId, keys, cancellationToken).ConfigureAwait(false);
            else
                details = (await reader.ReadMetricDetailsAsync(group.Key.ProcessorId, keys, cancellationToken)
                    .ConfigureAwait(false)).Select(AggregateOeeMetricEvidence.FromDetail).ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            var byKey = new Dictionary<OperationalMetricEvaluationKey, AggregateOeeMetricEvidence>();
            foreach (var detail in details)
            {
                if (detail.ProcessorId != group.Key.ProcessorId || !requested.Contains(detail.Key) ||
                    !byKey.TryAdd(detail.Key, detail))
                    throw new InvalidDataException("Aggregate evidence reader received foreign or duplicate metric identity.");
            }
            foreach (var item in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results[item.Index] = AggregateOeeOperandQualification.Materialize(item.Report!, byKey, requireExactDependencies);
            }
        }
        return results;
    }

    private static IEnumerable<OperationalMetricEvaluationKey> Keys(ShiftOperationalMetricReport report)
    {
        var period = new OperationalMetricPeriodId.Shift(report.ShiftOccurrenceId);
        return Definitions.Where(id => AggregateOeeOperandQualification.IsEligible(report.Metrics.SingleOrDefault(x => x.DefinitionId == id), id))
            .Select(id => new OperationalMetricEvaluationKey(report.MachineId, period, id, report.ContextKey));
    }

}
