namespace FactoryConnect.Api.Reporting;

public sealed record HistoricalFactoryOeeRequest(IReadOnlyList<ProductionDayShiftReportingSourceRequest> Sources);
public sealed record HistoricalFactoryOeeResponse(
    string SiteId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences,
    decimal? Availability, decimal? Performance, decimal? Quality, decimal? Oee,
    string Scope);

public sealed record HistoricalSelectedOeeResponse(
    DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences,
    decimal? Availability, decimal? Performance, decimal? Quality, decimal? Oee,
    string Scope, IReadOnlyList<OeeBlockerResponse>? Blockers = null);
