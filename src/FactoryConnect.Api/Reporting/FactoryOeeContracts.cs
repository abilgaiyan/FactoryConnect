namespace FactoryConnect.Api.Reporting;

public sealed record FactoryOeeRequest(IReadOnlyList<ProductionDayShiftReportingSourceRequest> Sources);

public sealed record FactoryOeeResponse(
    string SiteId, DateOnly BusinessDate,
    int ExpectedOccurrences, int QualifiedOccurrences,
    decimal? Availability, decimal? Performance, decimal? Quality, decimal? Oee,
    string Scope);
