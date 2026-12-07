namespace FactoryConnect.Abstractions;

public interface IDurableObservationReader
{
    ValueTask<ObservationReadBatch> ReadAsync(
        ObservationReadRequest request,
        CancellationToken cancellationToken = default);
}

public interface ICounterPeriodObservationReader
{
    ValueTask<IReadOnlyList<DurableMachineObservation>> ReadCounterPeriodAsync(
        ObservationStreamId stream, ObservationPosition through,
        DateTimeOffset fromInclusive, DateTimeOffset toExclusive, string source, string address,
        CancellationToken cancellationToken = default);
}
