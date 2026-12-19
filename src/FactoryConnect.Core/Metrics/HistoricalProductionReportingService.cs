using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public sealed class HistoricalProductionReportingService(
    IHistoricalProductionEvidenceReader evidenceReader)
{
    private readonly IHistoricalProductionEvidenceReader _evidenceReader =
        evidenceReader ?? throw new ArgumentNullException(nameof(evidenceReader));

    public async ValueTask<HistoricalProductionReport> ReadAsync(
        HistoricalProductionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Sources);
        cancellationToken.ThrowIfCancellationRequested();

        var sources = request.Sources.ToArray();

        var dayCount = request.ThroughInclusive.DayNumber -
            request.FromInclusive.DayNumber + 1;

        if (dayCount is < 1 or > 31 ||
            sources.Length == 0 ||
            sources.Length > 300 / dayCount)
            throw new ArgumentException(
                "Select at most 31 days and 300 machine-day combinations.",
                nameof(request));

        var machines = new HashSet<MachineId>();

        foreach (var source in sources)
        {
            if (source is null ||
                source.MachineId.IsEmpty ||
                string.IsNullOrWhiteSpace(source.SiteId.Value) ||
                !machines.Add(source.MachineId))
                throw new ArgumentException(
                    "Select one valid reporting source per machine.",
                    nameof(request));
        }

        var days = Enumerable.Range(0, dayCount)
            .Select(offset => request.FromInclusive.AddDays(offset))
            .ToArray();

        var expected = sources
            .SelectMany(source => days.Select(day =>
                (Source: source,
                 Day: new ProductionDayId(source.SiteId, day))))
            .ToArray();

        var expectedKeys = expected.ToHashSet();

        var evidence = await _evidenceReader.ReadAsync(
            request with { Sources = sources },
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(evidence);

        var byDay = new Dictionary<
            (HistoricalProductionSource, ProductionDayId),
            HistoricalProductionDayEvidence>();

        foreach (var entry in evidence)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry is null ||
                !expectedKeys.Contains(
                    (entry.Source, entry.ProductionDayId)) ||
                !byDay.TryAdd(
                    (entry.Source, entry.ProductionDayId), entry))
                throw new InvalidOperationException(
                    "Duplicate or unexpected machine-day evidence.");
        }

        var machineDays =
            new List<HistoricalProductionMachineDayReport>();

        var seenOccurrences =
            new HashSet<(MachineId, ShiftOccurrenceId)>();

        var occurrenceCount = 0;

        foreach (var key in expected)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byDay.TryGetValue(key, out var entry);

            if (entry is not null)
                ArgumentNullException.ThrowIfNull(entry.Occurrences);

            if (entry?.Roster is null)
            {
                if (entry is not null && entry.Occurrences.Count != 0)
                    throw new InvalidOperationException(
                        "Occurrence evidence exists without roster coverage.");

                machineDays.Add(new HistoricalProductionMachineDayReport(
                    key.Source,
                    key.Day,
                    null,
                    null,
                    HistoricalProductionRosterStatus.Missing,
                    [],
                    HistoricalProductionAggregateCalculator.Calculate(
                        [], false, cancellationToken)));

                continue;
            }

            var roster = entry.Roster;

            if (roster.MachineId != key.Source.MachineId ||
                roster.ProductionDayId != key.Day)
                throw new InvalidOperationException(
                    "Historical production roster identity mismatch.");

            if (entry.Occurrences.Count != roster.Occurrences.Count)
                throw new InvalidOperationException(
                    "Historical production occurrence alignment failed.");

            var occurrenceEvidence = new Dictionary<
                ShiftOccurrenceId,
                HistoricalProductionOccurrenceEvidence>();

            foreach (var row in entry.Occurrences)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (row is null ||
                    row.Ownership is null ||
                    !occurrenceEvidence.TryAdd(
                        row.Ownership.ShiftOccurrenceId, row))
                    throw new InvalidOperationException(
                        "Duplicate or invalid occurrence evidence.");
            }

            var occurrenceReports =
                new List<HistoricalProductionOccurrenceReport>();

            foreach (var ownership in roster.Occurrences)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (++occurrenceCount > 900)
                    throw new ArgumentException(
                        "Select at most 900 shift occurrences.",
                        nameof(request));

                if (!seenOccurrences.Add(
                        (ownership.MachineId, ownership.ShiftOccurrenceId)) ||
                    !occurrenceEvidence.TryGetValue(
                        ownership.ShiftOccurrenceId, out var row) ||
                    row.Ownership != ownership)
                    throw new InvalidOperationException(
                        "Conflicting historical shift occurrence ownership.");

                occurrenceReports.Add(
                    HistoricalProductionOccurrenceCalculator.Calculate(row));
            }

            var unscheduled = roster.Occurrences.Count == 0;

            var result = unscheduled
                ? new HistoricalProductionResult(
                    HistoricalProductionResultStatus.Unscheduled,
                    null, null, null, null, null, null, 0, 0)
                : HistoricalProductionAggregateCalculator.Calculate(
                    occurrenceReports.Select(row => row.Result).ToArray(),
                    true,
                    cancellationToken);

            machineDays.Add(new HistoricalProductionMachineDayReport(
                key.Source,
                key.Day,
                roster.ProductionLineId,
                roster.Revision,
                unscheduled
                    ? HistoricalProductionRosterStatus.Unscheduled
                    : HistoricalProductionRosterStatus.Scheduled,
                occurrenceReports.ToArray(),
                result));
        }

        var daily = new List<HistoricalProductionDayReport>();

        foreach (var group in machineDays
            .GroupBy(row => row.ProductionDayId.BusinessDate)
            .OrderBy(group => group.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var rows = group.ToArray();

            var covered = rows.Count(row =>
                row.RosterStatus != HistoricalProductionRosterStatus.Missing);

            var unscheduled = rows.Count(row =>
                row.RosterStatus == HistoricalProductionRosterStatus.Unscheduled);

            var result = HistoricalProductionAggregateCalculator.Calculate(
                rows.Select(row => row.Result).ToArray(),
                covered == sources.Length,
                cancellationToken);

            daily.Add(new HistoricalProductionDayReport(
                group.Key,
                sources.Length,
                covered,
                unscheduled,
                result));
        }

        var coveredMachineDays = machineDays.Count(row =>
            row.RosterStatus != HistoricalProductionRosterStatus.Missing);

        var total = HistoricalProductionAggregateCalculator.Calculate(
            machineDays.Select(row => row.Result).ToArray(),
            coveredMachineDays == expected.Length,
            cancellationToken);

        return new HistoricalProductionReport(
            request.FromInclusive,
            request.ThroughInclusive,
            expected.Length,
            coveredMachineDays,
            machineDays.Count(row =>
                row.RosterStatus == HistoricalProductionRosterStatus.Unscheduled),
            dayCount,
            daily.Count(row =>
                row.CoveredMachineDays == row.ExpectedMachineDays),
            daily.Count(row =>
                row.Result.Status == HistoricalProductionResultStatus.Calculated),
            machineDays.ToArray(),
            daily.ToArray(),
            total);
    }
}
