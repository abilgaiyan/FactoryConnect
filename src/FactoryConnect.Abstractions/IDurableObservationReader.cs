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
        DateTimeOffset from, DateTimeOffset to, string source, string address,
        CancellationToken cancellationToken = default);
}
