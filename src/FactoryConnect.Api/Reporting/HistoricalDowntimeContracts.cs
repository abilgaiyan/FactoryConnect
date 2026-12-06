namespace FactoryConnect.Api.Reporting;

public sealed record DowntimeReasonResponse(string ReasonCode, decimal Seconds);
public sealed record HistoricalDowntimeResponse(string SiteId, Guid? MachineId, string? ProductionLineId,
    DateOnly From, DateOnly Through, int ExpectedOccurrences, int QualifiedOccurrences,
    IReadOnlyList<DowntimeReasonResponse>? Classified, decimal? UnclassifiedSeconds,
    decimal? TotalSeconds, string Unit, string Scope);
