using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>
/// Validates scheduled and explicit empty roster coverage.
/// Missing shift rows alone never establish an unscheduled day.
/// </summary>
internal static class AggregateRosterCoverage
{
    internal sealed record EmptyDay(
        OperationalMetricReportingSource Source,
        ProductionDayId ProductionDayId,
        ProductionLineId ProductionLineId);

    internal static IReadOnlyList<EmptyDay>? Validate(
        ProductionDayShiftOperationalMetricQuery query,
        ProductionDayShiftRosterReadResult covered,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var reports = covered.Reports;
        var selected = query.Sources
            .Select(x => (x.Source, x.ProductionDayId))
            .ToHashSet();

        if (reports.Any(x =>
                !selected.Contains((x.Source, x.ProductionDayId)) ||
                x.ContextKey != query.ContextKey) ||
            reports.GroupBy(x =>
                (x.Source.MachineId, x.ShiftOccurrenceId))
                .Any(g => g.Count() > 1))
        {
            throw new InvalidDataException(
                "Aggregate reporting received foreign or duplicate shift occurrences.");
        }

        var represented = reports
            .Select(x => (x.Source, x.ProductionDayId))
            .ToHashSet();

        var sourceByDay = query.Sources.ToDictionary(
            x => (x.Source.MachineId, x.ProductionDayId));

        var emptyDays = new List<EmptyDay>();

        foreach (var roster in covered.EmptyRosters)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (roster.Occurrences.Count != 0 ||
                !sourceByDay.TryGetValue(
                    (roster.MachineId, roster.ProductionDayId),
                    out var selection) ||
                !represented.Add(
                    (selection.Source, roster.ProductionDayId)))
            {
                throw new InvalidDataException(
                    "Aggregate reporting received foreign or conflicting empty roster coverage.");
            }

            emptyDays.Add(new(
                selection.Source,
                roster.ProductionDayId,
                roster.ProductionLineId));
        }

        return selected.SetEquals(represented)
            ? emptyDays
            : null;
    }
}