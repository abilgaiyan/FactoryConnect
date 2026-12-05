namespace FactoryConnect.Api.Reporting;

public sealed record HistoricalAvailabilityLossResponse(
    string SiteId, Guid? MachineId, string? ProductionLineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences, decimal? PlannedSeconds,
    decimal? RunningSeconds, decimal? NonRunningPlannedSeconds, decimal? LossRatio,
    string DurationUnit, string Scope);
