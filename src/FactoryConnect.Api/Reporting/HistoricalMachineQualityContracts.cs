namespace FactoryConnect.Api.Reporting;

public sealed record HistoricalMachineQualityResponse(
    string SiteId, Guid MachineId, DateOnly From, DateOnly Through,
    int ExpectedOccurrences, int QualifiedOccurrences,
    decimal? TotalQuantity, decimal? GoodQuantity, decimal? RejectedQuantity,
    decimal? Quality, decimal? RejectionRate, string QuantityUnit, string Scope);
