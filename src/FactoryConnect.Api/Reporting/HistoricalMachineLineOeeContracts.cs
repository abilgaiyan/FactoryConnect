namespace FactoryConnect.Api.Reporting;

public sealed record HistoricalMachineOeeResponse(
    string SiteId, Guid MachineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences,
    decimal? Availability, decimal? Performance, decimal? Quality, decimal? Oee,
    string Scope, IReadOnlyList<OeeBlockerResponse>? Blockers = null);

public sealed record OeeBlockerResponse(string Code, Guid MachineId, string SiteId, DateOnly BusinessDate,
    string? ShiftId, DateTimeOffset? StartsAtUtc, DateTimeOffset? EndsAtUtc);

public sealed record HistoricalLineOeeResponse(
    string SiteId, string ProductionLineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences,
    decimal? Availability, decimal? Performance, decimal? Quality, decimal? Oee,
    string Scope);

