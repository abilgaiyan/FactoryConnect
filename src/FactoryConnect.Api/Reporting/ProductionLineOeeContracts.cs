namespace FactoryConnect.Api.Reporting;

public sealed record ProductionLineOeeRequest(IReadOnlyList<ProductionDayShiftReportingSourceRequest> Sources);

public sealed record ProductionLineOeeResponse(
    string SiteId, DateOnly BusinessDate, string ProductionLineId,
    int ExpectedOccurrences, int QualifiedOccurrences,
    decimal? Availability, decimal? Performance, decimal? Quality, decimal? Oee,
    string Scope);
