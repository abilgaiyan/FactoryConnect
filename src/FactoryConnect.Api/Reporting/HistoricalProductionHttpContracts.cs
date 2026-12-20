using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Api.Reporting;

public sealed record HistoricalProductionHttpSource(
    Guid MachineId,
    string? SiteId);

public sealed record HistoricalProductionHttpRequest(
    DateOnly FromInclusive,
    DateOnly ThroughInclusive,
    IReadOnlyList<HistoricalProductionHttpSource?>? Sources);

internal static class HistoricalProductionHttpRequestValidator
{
    internal static HistoricalProductionRequest Validate(
        HistoricalProductionHttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var days = request.ThroughInclusive.DayNumber -
            request.FromInclusive.DayNumber + 1;

        if (request.FromInclusive == default ||
            request.ThroughInclusive == default ||
            days is < 1 or > 31 ||
            request.Sources is null ||
            request.Sources.Count is < 1 or > 100 ||
            request.Sources.Count > 300 / days)
        {
            throw new ArgumentException(
                "Invalid historical production selection.",
                nameof(request));
        }

        var sources = new List<HistoricalProductionSource>(
            request.Sources.Count);

        var machines = new HashSet<Guid>();

        foreach (var source in request.Sources)
        {
            if (source is null ||
                source.MachineId == Guid.Empty ||
                string.IsNullOrWhiteSpace(source.SiteId) ||
                source.SiteId.Length > 256 ||
                !machines.Add(source.MachineId))
            {
                throw new ArgumentException(
                    "Invalid historical production source.",
                    nameof(request));
            }

            sources.Add(new HistoricalProductionSource(
                new MachineId(source.MachineId),
                new SiteId(source.SiteId)));
        }

        return new HistoricalProductionRequest(
            request.FromInclusive,
            request.ThroughInclusive,
            sources.ToArray());
    }
}
