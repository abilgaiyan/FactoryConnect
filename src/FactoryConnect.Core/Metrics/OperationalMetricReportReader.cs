using System.Collections.ObjectModel;
using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Bounded published summaries for aggregate reporting, not historical verification.</summary>
public interface IAggregateOeePublishedSummaryReader
{
    bool CanRead(OperationalMetricProjectionProcessorId processorId);

    ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadAsync(
        OperationalMetricProjectionProcessorId processorId, MachineId machineId,
        IReadOnlyList<OperationalMetricPeriodId> periods, OperationalMetricEvaluationContextKey contextKey,
        CancellationToken cancellationToken);
}

/// <summary>Selected publication claims and independent historical verification status, read together.</summary>
public sealed record DowntimePublishedCandidate(OperationalMetricProjectionSummary Summary,
    AggregateOeeMetricEvidence Evidence, HistoricalVerificationStatus VerificationStatus);

public interface IDowntimePublishedCandidateReader
{
    bool CanRead(OperationalMetricProjectionProcessorId processorId);
    ValueTask<IReadOnlyList<DowntimePublishedCandidate>> ReadAsync(
        OperationalMetricProjectionProcessorId processorId, MachineId machineId,
        IReadOnlyList<OperationalMetricPeriodId> periods, OperationalMetricEvaluationContextKey contextKey,
        CancellationToken cancellationToken);
}

internal enum DowntimeAvailabilityAuthority { Strict, Pending, Verified, Invalid, Missing }

internal sealed record DowntimeShiftEvidence(ShiftOperationalMetricReport? Report,
    AvailabilityLossOperands? Availability, DowntimeAvailabilityAuthority Authority);

public sealed class OperationalMetricReportReader : IOperationalMetricReportReader
{
    private readonly IOperationalMetricProjectionQueryReader _projectionReader;

    private readonly IAggregateOeePublishedSummaryReader? _publishedSummaries;

    private readonly IDowntimePublishedCandidateReader? _downtimeCandidates;

    public OperationalMetricReportReader(IOperationalMetricProjectionQueryReader projectionReader,
        IAggregateOeePublishedSummaryReader? publishedSummaries = null,
        IDowntimePublishedCandidateReader? downtimeCandidates = null)
    {
        ArgumentNullException.ThrowIfNull(projectionReader);
        _projectionReader = projectionReader;
        _publishedSummaries = publishedSummaries;
        _downtimeCandidates = downtimeCandidates;
    }

    public async ValueTask<IReadOnlyList<ShiftOperationalMetricReport?>> ReadShiftsAsync(
        OperationalMetricProjectionProcessorId processorId,
        MachineId machineId,
        IReadOnlyList<ShiftOccurrenceId> shiftOccurrenceIds,
        OperationalMetricEvaluationContextKey contextKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(shiftOccurrenceIds);
        var periods = shiftOccurrenceIds.Select(shift =>
            (OperationalMetricPeriodId)new OperationalMetricPeriodId.Shift(shift)).ToArray();
        foreach (var period in periods) ValidateIdentity(processorId, machineId, period, contextKey);
        cancellationToken.ThrowIfCancellationRequested();
        if (periods.Length == 0) return [];
        var summaries = _publishedSummaries is not null && _publishedSummaries.CanRead(processorId)
            ? await _publishedSummaries.ReadAsync(processorId, machineId, periods, contextKey, cancellationToken).ConfigureAwait(false)
            : await _projectionReader.ReadPeriodsSummariesAsync(
                processorId, machineId, periods, contextKey, cancellationToken).ConfigureAwait(false);
        return MaterializeShifts(processorId, machineId, shiftOccurrenceIds, periods, contextKey, summaries, cancellationToken);
    }

    /// <summary>Returns null only when the combined authoritative capability is unsupported.</summary>
    public async ValueTask<IReadOnlyList<(ShiftOperationalMetricReport? Report, AvailabilityLossOperands? Availability)>?>
        ReadShiftsWithAvailabilityAsync(OperationalMetricProjectionProcessorId processorId, MachineId machineId,
            IReadOnlyList<ShiftOccurrenceId> shiftOccurrenceIds, OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(shiftOccurrenceIds);
        var periods = shiftOccurrenceIds.Select(shift =>
            (OperationalMetricPeriodId)new OperationalMetricPeriodId.Shift(shift)).ToArray();
        foreach (var period in periods) ValidateIdentity(processorId, machineId, period, contextKey);
        cancellationToken.ThrowIfCancellationRequested();
        if (_projectionReader is not ICombinedOperationalMetricProjectionReader combined ||
            (_publishedSummaries is not null && _publishedSummaries.CanRead(processorId))) return null;
        if (periods.Length == 0) return [];
        var id = BuiltInOperationalMetricDefinitions.AvailabilityId;
        var (summaries, details) = await combined.ReadPeriodsWithDetailsAsync(processorId, machineId,
            periods, contextKey, id, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var reports = MaterializeShifts(processorId, machineId, shiftOccurrenceIds, periods, contextKey, summaries, cancellationToken);
        var expected = summaries.Where(s => s.Key.DefinitionId == id).ToDictionary(s => s.Key);
        var evidence = new Dictionary<OperationalMetricEvaluationKey, OperationalMetricReportDetail>();
        foreach (var detail in details)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!expected.TryGetValue(detail.Key, out var summary) ||
                !summary.Equals(new OperationalMetricProjectionSummary(detail)) ||
                !evidence.TryAdd(detail.Key, new OperationalMetricReportDetail(detail)))
                throw new InvalidDataException("Combined report reader returned inconsistent availability evidence.");
        }
        if (evidence.Count != expected.Count)
            throw new InvalidDataException("Combined report reader returned incomplete availability evidence.");
        var result = new (ShiftOperationalMetricReport? Report, AvailabilityLossOperands? Availability)[reports.Length];
        for (var i = 0; i < reports.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var report = reports[i];
            var key = new OperationalMetricEvaluationKey(machineId, periods[i], id, contextKey);
            result[i] = (report, report is not null && evidence.TryGetValue(key, out var detail)
                ? AvailabilityLossEvidenceReader.MaterializeCombined(report, detail) : null);
        }
        return result;
    }

    // Only the downtime roster pipeline calls this method. Other report and correction
    // readers retain their existing authority path.
    internal async ValueTask<DowntimeShiftEvidence[]?> ReadDowntimeShiftsAsync(
        OperationalMetricProjectionProcessorId processorId, MachineId machineId,
        IReadOnlyList<ShiftOccurrenceId> shiftOccurrenceIds, OperationalMetricEvaluationContextKey contextKey,
        CancellationToken cancellationToken)
    {
        if (_downtimeCandidates is null || !_downtimeCandidates.CanRead(processorId))
        {
            var strict = await ReadShiftsWithAvailabilityAsync(processorId, machineId,
                shiftOccurrenceIds, contextKey, cancellationToken).ConfigureAwait(false);
            return strict?.Select(item => new DowntimeShiftEvidence(item.Report, item.Availability,
                DowntimeAvailabilityAuthority.Strict)).ToArray();
        }
        ArgumentNullException.ThrowIfNull(shiftOccurrenceIds);
        var periods = shiftOccurrenceIds.Select(shift =>
            (OperationalMetricPeriodId)new OperationalMetricPeriodId.Shift(shift)).ToArray();
        foreach (var period in periods) ValidateIdentity(processorId, machineId, period, contextKey);
        cancellationToken.ThrowIfCancellationRequested();
        if (periods.Length == 0) return [];
        var candidates = await _downtimeCandidates.ReadAsync(processorId, machineId, periods,
            contextKey, cancellationToken).ConfigureAwait(false);
        var reports = MaterializeShifts(processorId, machineId, shiftOccurrenceIds, periods, contextKey,
            candidates.Select(item => item.Summary).ToArray(), cancellationToken);
        var id = BuiltInOperationalMetricDefinitions.AvailabilityId;
        var availability = candidates.Where(item => item.Summary.Key.DefinitionId == id)
            .ToDictionary(item => item.Summary.Key);
        var result = new DowntimeShiftEvidence[reports.Length];
        for (var i = 0; i < reports.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = new OperationalMetricEvaluationKey(machineId, periods[i], id, contextKey);
            if (!availability.TryGetValue(key, out var candidate))
            {
                result[i] = new(reports[i], null, DowntimeAvailabilityAuthority.Missing);
                continue;
            }
            var authority = candidate.VerificationStatus switch
            {
                HistoricalVerificationStatus.Pending => DowntimeAvailabilityAuthority.Pending,
                HistoricalVerificationStatus.Verified => DowntimeAvailabilityAuthority.Verified,
                HistoricalVerificationStatus.Invalid => DowntimeAvailabilityAuthority.Invalid,
                _ => throw new InvalidDataException("Unknown historical verification status.")
            };
            if (reports[i] is not { } report)
                throw new InvalidDataException("Availability candidate has no matching report.");
            result[i] = new(report, authority == DowntimeAvailabilityAuthority.Invalid ? null :
                AvailabilityLossEvidenceReader.MaterializeCandidate(report, candidate.Evidence), authority);
        }
        return result;
    }

    private static ShiftOperationalMetricReport?[] MaterializeShifts(
        OperationalMetricProjectionProcessorId processorId, MachineId machineId,
        IReadOnlyList<ShiftOccurrenceId> shiftOccurrenceIds, OperationalMetricPeriodId[] periods,
        OperationalMetricEvaluationContextKey contextKey, IReadOnlyList<OperationalMetricProjectionSummary> summaries,
        CancellationToken cancellationToken)
    {
        if (summaries.Any(summary => summary.ProcessorId != processorId ||
            summary.Key.MachineId != machineId || summary.Key.ContextKey != contextKey ||
            !periods.Contains(summary.Key.PeriodId)))
            throw new InvalidDataException("Projection summary reader returned data outside the requested reporting identity.");
        var reports = new ShiftOperationalMetricReport?[periods.Length];
        for (var index = 0; index < periods.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = MaterializeItems(processorId, machineId, periods[index], contextKey,
                summaries.Where(summary => summary.Key.PeriodId == periods[index]).ToArray());
            reports[index] = result is null ? null : new ShiftOperationalMetricReport(
                processorId, machineId, shiftOccurrenceIds[index], contextKey, result.SourceRevision, result.Metrics);
        }
        return reports;
    }

    public async ValueTask<ShiftOperationalMetricReport?> ReadShiftAsync(
        OperationalMetricProjectionProcessorId processorId,
        MachineId machineId,
        ShiftOccurrenceId shiftOccurrenceId,
        OperationalMetricEvaluationContextKey contextKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(shiftOccurrenceId);
        var periodId = new OperationalMetricPeriodId.Shift(shiftOccurrenceId);
        var result = await ReadItemsAsync(
            processorId,
            machineId,
            periodId,
            contextKey,
            cancellationToken).ConfigureAwait(false);

        return result is null
            ? null
            : new ShiftOperationalMetricReport(
                processorId,
                machineId,
                shiftOccurrenceId,
                contextKey,
                result.SourceRevision,
                result.Metrics);
    }

    public async ValueTask<ProductionDayOperationalMetricReport?> ReadProductionDayAsync(
        OperationalMetricProjectionProcessorId processorId,
        MachineId machineId,
        ProductionDayId productionDayId,
        OperationalMetricEvaluationContextKey contextKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(productionDayId);
        var periodId = new OperationalMetricPeriodId.ProductionDay(productionDayId);
        var result = await ReadItemsAsync(
            processorId,
            machineId,
            periodId,
            contextKey,
            cancellationToken).ConfigureAwait(false);

        return result is null
            ? null
            : new ProductionDayOperationalMetricReport(
                processorId,
                machineId,
                productionDayId,
                contextKey,
                result.SourceRevision,
                result.Metrics);
    }

    public async ValueTask<OperationalMetricReportDetail?> ReadMetricDetailAsync(
        OperationalMetricProjectionProcessorId processorId,
        MachineId machineId,
        OperationalMetricPeriodId periodId,
        OperationalMetricEvaluationContextKey contextKey,
        OperationalMetricDefinitionId definitionId,
        CancellationToken cancellationToken)
    {
        ValidateIdentity(processorId, machineId, periodId, contextKey);
        ArgumentNullException.ThrowIfNull(definitionId);

        var key = new OperationalMetricEvaluationKey(
            machineId,
            periodId,
            definitionId,
            contextKey);
        var projection = await _projectionReader.ReadDetailAsync(
            processorId,
            key,
            cancellationToken).ConfigureAwait(false);

        if (projection is null)
        {
            return null;
        }

        if (projection.ProcessorId != processorId || projection.Key != key)
        {
            throw new InvalidDataException(
                "Projection detail reader returned data outside the requested exact metric identity.");
        }

        return new OperationalMetricReportDetail(projection);
    }

    public ValueTask<IReadOnlyList<OperationalMetricReportDetail>> ReadMetricDetailsAsync(
        OperationalMetricProjectionProcessorId processorId, MachineId machineId,
        OperationalMetricPeriodId periodId, OperationalMetricEvaluationContextKey contextKey,
        IReadOnlyList<OperationalMetricDefinitionId> definitionIds, CancellationToken cancellationToken)
    {
        ValidateIdentity(processorId, machineId, periodId, contextKey);
        ArgumentNullException.ThrowIfNull(definitionIds);
        cancellationToken.ThrowIfCancellationRequested();
        var keys = definitionIds.Distinct().Select(id =>
            new OperationalMetricEvaluationKey(machineId, periodId, id, contextKey)).ToArray();
        return ReadMetricDetailsAsync(processorId, keys, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<OperationalMetricReportDetail>> ReadMetricDetailsAsync(
        OperationalMetricProjectionProcessorId processorId,
        IReadOnlyList<OperationalMetricEvaluationKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(processorId);
        ArgumentNullException.ThrowIfNull(keys);
        cancellationToken.ThrowIfCancellationRequested();
        var requested = keys.ToHashSet();
        foreach (var key in requested)
        {
            ArgumentNullException.ThrowIfNull(key);
            ValidateIdentity(processorId, key.MachineId, key.PeriodId, key.ContextKey);
        }
        if (requested.Count == 0) return [];
        var projections = await _projectionReader.ReadDetailsAsync(processorId, requested.ToArray(), cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var seen = new HashSet<OperationalMetricEvaluationKey>();
        foreach (var projection in projections)
        {
            if (projection.ProcessorId != processorId || !requested.Contains(projection.Key) || !seen.Add(projection.Key))
                throw new InvalidDataException("Projection detail reader returned foreign or duplicate metric identity.");
        }
        return projections.Select(static projection => new OperationalMetricReportDetail(projection)).ToArray();
    }

    private async ValueTask<PeriodReadResult?> ReadItemsAsync(
        OperationalMetricProjectionProcessorId processorId,
        MachineId machineId,
        OperationalMetricPeriodId periodId,
        OperationalMetricEvaluationContextKey contextKey,
        CancellationToken cancellationToken)
    {
        ValidateIdentity(processorId, machineId, periodId, contextKey);

        var summaries = await _projectionReader.ReadPeriodSummariesAsync(
            processorId,
            machineId,
            periodId,
            contextKey,
            cancellationToken).ConfigureAwait(false);

        return MaterializeItems(processorId, machineId, periodId, contextKey, summaries);
    }

    private static PeriodReadResult? MaterializeItems(
        OperationalMetricProjectionProcessorId processorId,
        MachineId machineId,
        OperationalMetricPeriodId periodId,
        OperationalMetricEvaluationContextKey contextKey,
        IReadOnlyList<OperationalMetricProjectionSummary> summaries)
    {
        if (summaries.Count == 0)
        {
            return null;
        }

        if (summaries.Any(summary =>
            summary.ProcessorId != processorId ||
            summary.Key.MachineId != machineId ||
            summary.Key.PeriodId != periodId ||
            summary.Key.ContextKey != contextKey))
        {
            throw new InvalidDataException(
                "Projection summary reader returned data outside the requested reporting identity.");
        }

        var duplicate = summaries
            .GroupBy(static summary => summary.Key.DefinitionId)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidDataException(
                $"Projection summary reader returned duplicate metric definition '{duplicate.Key.MetricKey}/{duplicate.Key.Version}'.");
        }

        var sourceRevision = summaries[0].SourceRevision;
        if (summaries.Any(summary => summary.SourceRevision != sourceRevision))
        {
            throw new InvalidDataException(
                "Projection summary reader returned mixed FC-026 source revisions for one period report.");
        }

        var metrics = summaries
            .OrderBy(static summary => summary.Key.DefinitionId.MetricKey, StringComparer.Ordinal)
            .ThenBy(static summary => summary.Key.DefinitionId.Version, StringComparer.Ordinal)
            .Select(static summary => new OperationalMetricReportItem(summary))
            .ToArray();

        return new PeriodReadResult(
            sourceRevision,
            new ReadOnlyCollection<OperationalMetricReportItem>(metrics));
    }

    private static void ValidateIdentity(
        OperationalMetricProjectionProcessorId processorId,
        MachineId machineId,
        OperationalMetricPeriodId periodId,
        OperationalMetricEvaluationContextKey contextKey)
    {
        ArgumentNullException.ThrowIfNull(processorId);
        if (machineId.IsEmpty)
        {
            throw new ArgumentException("Machine ID is required.", nameof(machineId));
        }

        ArgumentNullException.ThrowIfNull(periodId);
        ArgumentNullException.ThrowIfNull(contextKey);
        contextKey.Validate();
    }

    private sealed record PeriodReadResult(
        MetricAggregationCheckpoint SourceRevision,
        ReadOnlyCollection<OperationalMetricReportItem> Metrics);
}
