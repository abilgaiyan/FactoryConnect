namespace FactoryConnect.Api.Reporting;

public sealed record DowntimeReasonResponse(string ReasonCode, decimal Seconds);
public sealed record HistoricalDowntimeResponse(string SiteId, Guid? MachineId, string? ProductionLineId,
    DateOnly From, DateOnly Through, int ExpectedOccurrences, int QualifiedOccurrences,
    IReadOnlyList<DowntimeReasonResponse>? Classified, decimal? UnclassifiedSeconds,
    decimal? TotalSeconds, string Unit, string Scope)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HistoricalDowntimeVerificationResponse? AvailabilityVerification { get; init; }
}

public sealed record HistoricalDowntimeVerificationResponse(int StrictOccurrences, int PendingOccurrences,
    int VerifiedOccurrences, int InvalidOccurrences, int MissingOccurrences);
