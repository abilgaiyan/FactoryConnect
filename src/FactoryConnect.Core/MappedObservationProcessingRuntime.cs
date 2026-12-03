using FactoryConnect.Abstractions;

namespace FactoryConnect.Core;

public sealed class MappedObservationProcessingRuntime
{
    private readonly IDurableMappedObservationReader _reader;
    private readonly IMachineStateActivityCursorReader _cursorReader;
    private readonly IMappedMachineObservationProcessor _processor;
    private readonly ObservationStreamId _streamId;
    private readonly ObservationProcessingRuntimeOptions _options;
    private readonly IObservationReadRetryPolicy? _readRetryPolicy;

    public MappedObservationProcessingRuntime(
        IDurableMappedObservationReader reader,
        IMachineStateActivityCursorReader cursorReader,
        IMappedMachineObservationProcessor processor,
        ObservationStreamId streamId,
        ObservationProcessingRuntimeOptions options,
        IObservationReadRetryPolicy? readRetryPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(cursorReader);
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(streamId);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(processor.ProcessorId);

        _reader = reader;
        _cursorReader = cursorReader;
        _processor = processor;
        _streamId = streamId;
        _options = options;
        _readRetryPolicy = readRetryPolicy;
    }

    public MappedObservationProcessingRuntime(
        IDurableMappedObservationReader reader,
        IMachineStateActivityProjectionStore projectionStore,
        IMappedMachineObservationProcessor processor,
        ObservationStreamId streamId,
        ObservationProcessingRuntimeOptions options)
        : this(
            reader,
            new ProjectionStoreCursorReader(projectionStore),
            processor,
            streamId,
            options)
    {
    }

    public async Task<MappedObservationReadBatch> RunCycleAsync(
        CancellationToken cancellationToken = default)
    {
        MappedObservationReadBatch batch;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var afterPosition = await _cursorReader.ReadAsync(
                    _processor.ProcessorId, _streamId, cancellationToken);
                batch = await _reader.ReadAsync(
                    new MappedObservationReadRequest(
                        _streamId, afterPosition, _options.BatchSize),
                    cancellationToken);
                break;
            }
            catch (Exception exception) when (
                !cancellationToken.IsCancellationRequested &&
                _readRetryPolicy is not null &&
                _readRetryPolicy.ShouldRetry(exception))
            {
                await _readRetryPolicy.DelayAsync(exception, cancellationToken);
            }
        }

        if (batch.Observations.Count > 0)
        {
            await _processor.ProcessAsync(
                batch.Observations,
                cancellationToken);
        }

        return batch;
    }

    private sealed class ProjectionStoreCursorReader :
        IMachineStateActivityCursorReader
    {
        private readonly IMachineStateActivityProjectionStore _projectionStore;

        public ProjectionStoreCursorReader(
            IMachineStateActivityProjectionStore projectionStore)
        {
            ArgumentNullException.ThrowIfNull(projectionStore);
            _projectionStore = projectionStore;
        }

        public async ValueTask<ObservationPosition?> ReadAsync(
            ObservationProcessorId stateProcessorId,
            ObservationStreamId observationStreamId,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(stateProcessorId);
            ArgumentNullException.ThrowIfNull(observationStreamId);

            var projection = await _projectionStore.ReadAsync(
                stateProcessorId,
                observationStreamId,
                cancellationToken);
            return projection?.Position;
        }
    }
}
