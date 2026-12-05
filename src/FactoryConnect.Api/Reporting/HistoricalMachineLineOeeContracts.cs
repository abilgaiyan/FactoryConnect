namespace FactoryConnect.Api.Reporting;

public sealed record HistoricalMachineOeeResponse(
    string SiteId, Guid MachineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences,
    decimal? Availability, decimal? Performance, decimal? Quality, decimal? Oee,
    string Scope);

public sealed record HistoricalLineOeeResponse(
    string SiteId, string ProductionLineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences,
    decimal? Availability, decimal? Performance, decimal? Quality, decimal? Oee,
    string Scope);

