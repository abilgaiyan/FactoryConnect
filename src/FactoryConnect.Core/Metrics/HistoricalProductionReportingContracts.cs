using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public sealed record HistoricalProductionSource(
    MachineId MachineId,
    SiteId SiteId);

public sealed record HistoricalProductionRequest(
    DateOnly FromInclusive,
    DateOnly ThroughInclusive,
    IReadOnlyList<HistoricalProductionSource> Sources);

public enum HistoricalProductionRosterStatus
{
    Missing,
    Unscheduled,
    Scheduled
}

public enum HistoricalProductionResultStatus
{
    Calculated,
    Unavailable,
    Unscheduled
}

public sealed record HistoricalProductionTargetEvidence(
    Guid TargetRevisionId,
    MachineId MachineId,
    string AssignmentId,
    string ShiftId,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset EndsAtUtc,
    int RevisionNumber,
    decimal TargetQuantity,
    string QuantityUnit,
    string? ProductionOrder,
    string? PartNumber,
    string? Operation);

public sealed record HistoricalProductionAcceptedEvidence(
    Guid PublicationId,
    MachineId MachineId,
    string AssignmentId,
    string ShiftId,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset EndsAtUtc,
    long AcceptedQuantity,
    string QuantityUnit,
    string? ProductionOrder,
    string? PartNumber,
    string? Operation,
    string Coverage);

public sealed record HistoricalProductionOccurrenceEvidence(
    MachineShiftOccurrenceOwnership Ownership,
    IReadOnlyList<HistoricalProductionTargetEvidence> TargetRevisions,
    HistoricalProductionAcceptedEvidence? AcceptedProduction);

public sealed record HistoricalProductionDayEvidence(
    HistoricalProductionSource Source,
    ProductionDayId ProductionDayId,
    MachineShiftOccurrenceRoster? Roster,
    IReadOnlyList<HistoricalProductionOccurrenceEvidence> Occurrences);

public sealed record HistoricalProductionResult(
    HistoricalProductionResultStatus Status,
    string? Reason,
    string? QuantityUnit,
    decimal? PlannedQuantity,
    long? AcceptedQuantity,
    decimal? Shortfall,
    decimal? AttainmentPercent,
    int ScheduledOccurrences,
    int QualifiedOccurrences);

public sealed record HistoricalProductionOccurrenceReport(
    MachineShiftOccurrenceOwnership Ownership,
    Guid? TargetRevisionId,
    int? TargetRevisionNumber,
    Guid? AcceptedPublicationId,
    HistoricalProductionResult Result);

public sealed record HistoricalProductionMachineDayReport(
    HistoricalProductionSource Source,
    ProductionDayId ProductionDayId,
    ProductionLineId? ProductionLineId,
    MachineShiftOccurrenceRosterRevision? RosterRevision,
    HistoricalProductionRosterStatus RosterStatus,
    IReadOnlyList<HistoricalProductionOccurrenceReport> Occurrences,
    HistoricalProductionResult Result);

public sealed record HistoricalProductionDayReport(
    DateOnly BusinessDate,
    int ExpectedMachineDays,
    int CoveredMachineDays,
    int UnscheduledMachineDays,
    HistoricalProductionResult Result);

public sealed record HistoricalProductionReport(
    DateOnly FromInclusive,
    DateOnly ThroughInclusive,
    int ExpectedMachineDays,
    int CoveredMachineDays,
    int UnscheduledMachineDays,
    int ExpectedDays,
    int CoveredDays,
    int QualifiedDays,
    IReadOnlyList<HistoricalProductionMachineDayReport> MachineDays,
    IReadOnlyList<HistoricalProductionDayReport> Daily,
    HistoricalProductionResult Total);

public interface IHistoricalProductionEvidenceReader
{
    ValueTask<IReadOnlyList<HistoricalProductionDayEvidence>> ReadAsync(
        HistoricalProductionRequest request,
        CancellationToken cancellationToken);
}
