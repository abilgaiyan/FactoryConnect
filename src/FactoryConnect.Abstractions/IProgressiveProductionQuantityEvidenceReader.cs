namespace FactoryConnect.Abstractions;

// Progress is the last qualified source position, not necessarily the last
// positive quantity. A reader must stop before any unresolved source interval.
public sealed record ProductionQuantityReadProgress(
    ObservationStreamId StreamId,
    ObservationPosition? AcceptedThrough,
    int ProcessedCount,
    IReadOnlyList<DurableProductionQuantityEvidence> Evidence);

public interface IProgressiveProductionQuantityEvidenceReader : IProductionQuantityEvidenceReader
{
    Task<ProductionQuantityReadProgress> ReadProgressAsync(
        ObservationStreamId streamId,
        ObservationPosition? afterPosition,
        int batchSize,
        CancellationToken cancellationToken);
}
