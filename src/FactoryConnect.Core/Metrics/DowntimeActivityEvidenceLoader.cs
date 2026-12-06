using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Loads durable activity through a caller-qualified frontier. A successful read
/// does not independently establish temporal coverage or publication revision identity.</summary>
public sealed class DowntimeActivityEvidenceLoader(IProductionContextActivityReader reader)
{
    public async Task<IReadOnlyList<DurableMachineActivityPeriod>?> ReadAsync(
        ObservationStreamId stream, ObservationProcessorId processor,
        ObservationPosition evaluatedThrough, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken)
    {
        if (fromUtc.Offset != TimeSpan.Zero || toUtc.Offset != TimeSpan.Zero || fromUtc >= toUtc)
            throw new ArgumentException("Invalid UTC interval.");
        const int pageSize = 1000;
        const int maximum = 100000;
        var result = new List<DurableMachineActivityPeriod>();
        ObservationPosition? after = null;
        var count = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await reader.ReadAsync(stream,after,pageSize,cancellationToken);
            if (page.Count > pageSize) return null;
            foreach (var item in page)
            {
                if (item.StreamId != stream || item.ProcessorId != processor ||
                    item.Period.MachineId != stream.MachineId ||
                    (after is not null && item.Position <= after))
                    return null;
                if (item.Position > evaluatedThrough) return result;
                if (++count > maximum) return null;
                after = item.Position;
                if (item.Period.EndedAt < item.Period.StartedAt) return null;
                if (item.Period.StartedAt < toUtc && item.Period.EndedAt > fromUtc)
                    result.Add(item);
                if (item.Position == evaluatedThrough) return result;
            }
            if (page.Count < pageSize) return result;
        }
    }
}
