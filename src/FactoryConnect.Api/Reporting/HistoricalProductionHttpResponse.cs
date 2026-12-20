using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Api.Reporting;

public sealed record HistoricalProductionResultResponse(
    string Status,
    string? Reason,
    string? QuantityUnit,
    decimal? PlannedQuantity,
    [property: System.Text.Json.Serialization.JsonNumberHandling(
        System.Text.Json.Serialization.JsonNumberHandling.WriteAsString |
        System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString)]
    long? AcceptedQuantity,
    decimal? Shortfall,
    decimal? AttainmentPercent,
    int ScheduledOccurrences,
    int QualifiedOccurrences);

public sealed record HistoricalProductionOccurrenceResponse(
    Guid MachineId,
    string SiteId,
    string ProductionLineId,
    string ShiftScheduleAssignmentId,
    string ShiftId,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset EndsAtUtc,
    Guid? TargetRevisionId,
    int? TargetRevisionNumber,
    Guid? AcceptedPublicationId,
    HistoricalProductionResultResponse Result);

public sealed record HistoricalProductionMachineDayResponse(
    Guid MachineId,
    string SiteId,
    DateOnly BusinessDate,
    string? ProductionLineId,
    [property: System.Text.Json.Serialization.JsonNumberHandling(
        System.Text.Json.Serialization.JsonNumberHandling.WriteAsString |
        System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString)]
    ulong? RosterRevision,
    string RosterStatus,
    IReadOnlyList<HistoricalProductionOccurrenceResponse> Occurrences,
    HistoricalProductionResultResponse Result);

public sealed record HistoricalProductionDayResponse(
    DateOnly BusinessDate,
    int ExpectedMachineDays,
    int CoveredMachineDays,
    int UnscheduledMachineDays,
    HistoricalProductionResultResponse Result);

public sealed record HistoricalProductionResponse(
    DateOnly FromInclusive,
    DateOnly ThroughInclusive,
    int ExpectedMachineDays,
    int CoveredMachineDays,
    int UnscheduledMachineDays,
    int ExpectedDays,
    int CoveredDays,
    int QualifiedDays,
    IReadOnlyList<HistoricalProductionMachineDayResponse> MachineDays,
    IReadOnlyList<HistoricalProductionDayResponse> Daily,
    HistoricalProductionResultResponse Total);

internal static class HistoricalProductionHttpMapper
{
    internal static HistoricalProductionResponse ToResponse(
        HistoricalProductionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return new HistoricalProductionResponse(
            report.FromInclusive,
            report.ThroughInclusive,
            report.ExpectedMachineDays,
            report.CoveredMachineDays,
            report.UnscheduledMachineDays,
            report.ExpectedDays,
            report.CoveredDays,
            report.QualifiedDays,
            report.MachineDays.Select(MapMachineDay).ToArray(),
            report.Daily.Select(MapDay).ToArray(),
            MapResult(report.Total));
    }

    private static HistoricalProductionMachineDayResponse MapMachineDay(
        HistoricalProductionMachineDayReport report) =>
        new(
            report.Source.MachineId.Value,
            report.Source.SiteId.Value,
            report.ProductionDayId.BusinessDate,
            report.ProductionLineId?.Value,
            report.RosterRevision?.Value,
            report.RosterStatus switch
            {
                HistoricalProductionRosterStatus.Missing => "missing",
                HistoricalProductionRosterStatus.Unscheduled => "unscheduled",
                HistoricalProductionRosterStatus.Scheduled => "scheduled",
                _ => throw new InvalidOperationException(
                    "Unsupported historical production roster status.")
            },
            report.Occurrences.Select(MapOccurrence).ToArray(),
            MapResult(report.Result));

    private static HistoricalProductionOccurrenceResponse MapOccurrence(
        HistoricalProductionOccurrenceReport report)
    {
        var ownership = report.Ownership;
        var shift = ownership.ShiftOccurrenceId;

        return new(
            ownership.MachineId.Value,
            shift.SiteId.Value,
            ownership.ProductionLineId.Value,
            shift.ShiftScheduleAssignmentId.Value,
            shift.ShiftId.Value,
            shift.StartsAtUtc,
            shift.EndsAtUtc,
            report.TargetRevisionId,
            report.TargetRevisionNumber,
            report.AcceptedPublicationId,
            MapResult(report.Result));
    }

    private static HistoricalProductionDayResponse MapDay(
        HistoricalProductionDayReport report) =>
        new(
            report.BusinessDate,
            report.ExpectedMachineDays,
            report.CoveredMachineDays,
            report.UnscheduledMachineDays,
            MapResult(report.Result));

    private static HistoricalProductionResultResponse MapResult(
        HistoricalProductionResult result) =>
        new(
            result.Status switch
            {
                HistoricalProductionResultStatus.Calculated => "calculated",
                HistoricalProductionResultStatus.Unavailable => "unavailable",
                HistoricalProductionResultStatus.Unscheduled => "unscheduled",
                _ => throw new InvalidOperationException(
                    "Unsupported historical production result status.")
            },
            result.Reason,
            result.QuantityUnit,
            result.PlannedQuantity,
            result.AcceptedQuantity,
            result.Shortfall,
            result.AttainmentPercent,
            result.ScheduledOccurrences,
            result.QualifiedOccurrences);
}
