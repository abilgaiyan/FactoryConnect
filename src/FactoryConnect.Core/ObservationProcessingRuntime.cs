using FactoryConnect.Abstractions;

namespace FactoryConnect.Core;

public sealed class ObservationProcessingRuntime
{
    private readonly IDurableObservationReader _reader;
    private readonly IObservationProcessingCheckpointStore _checkpointStore;
    private readonly IObservationProcessor _processor;
    private readonly ObservationStreamId _streamId;
    private readonly ObservationProcessingRuntimeOptions _options;
    private readonly IObservationReadRetryPolicy? _readRetryPolicy;
    private ObservationProcessingCheckpoint? _checkpoint;
    private bool _checkpointRestored;

    public ObservationProcessingRuntime(
        IDurableObservationReader reader,
        IObservationProcessingCheckpointStore checkpointStore,
        IObservationProcessor processor,
        ObservationStreamId streamId,
        ObservationProcessingRuntimeOptions options)
        : this(reader, checkpointStore, processor, streamId, options, null)
    {
    }

    public ObservationProcessingRuntime(
        IDurableObservationReader reader,
        IObservationProcessingCheckpointStore checkpointStore,
        IObservationProcessor processor,
        ObservationStreamId streamId,
        ObservationProcessingRuntimeOptions options,
        IObservationReadRetryPolicy? readRetryPolicy)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(checkpointStore);
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(streamId);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(processor.ProcessorId);

        _reader = reader;
        _checkpointStore = checkpointStore;
        _processor = processor;
        _streamId = streamId;
        _options = options;
        _readRetryPolicy = readRetryPolicy;
    }

    public async Task<ObservationReadBatch> RunCycleAsync(
        CancellationToken cancellationToken = default)
    {
        await RestoreCheckpointAsync(cancellationToken);

        var request = new ObservationReadRequest(
            _streamId, _checkpoint?.Position, _options.BatchSize);
        ObservationReadBatch batch;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                batch = await _reader.ReadAsync(request, cancellationToken);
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

        if (batch.Observations.Count == 0)
        {
            return batch;
        }

        await _processor.ProcessAsync(
            batch.Observations,
            cancellationToken);

        var nextCheckpoint = new ObservationProcessingCheckpoint(
            _processor.ProcessorId,
            _streamId,
            batch.Observations[^1].Position);

        await CommitCheckpointAsync(nextCheckpoint, cancellationToken);

        _checkpoint = nextCheckpoint;

        return batch;
    }

    public async Task RunAsync(
        CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var batch = await RunCycleAsync(cancellationToken);

            if (batch.Observations.Count > 0 ||
                cancellationToken.IsCancellationRequested)
            {
                continue;
            }

            try
            {
                await Task.Delay(
                    _options.PollingInterval,
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    // Processing has already completed. Reconcile only the checkpoint write;
    // never invoke the processor again inside this recovery loop.
    private async Task CommitCheckpointAsync(
        ObservationProcessingCheckpoint nextCheckpoint,
        CancellationToken cancellationToken)
    {
        var commit = new ObservationProcessingCommit(_checkpoint, nextCheckpoint);
        var reconcile = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (reconcile)
                {
                    var persisted = await _checkpointStore.ReadCheckpointAsync(
                        _processor.ProcessorId, _streamId, cancellationToken);
                    if (persisted == nextCheckpoint)
                    {
                        return;
                    }

                    if (persisted != _checkpoint)
                    {
                        throw new InvalidOperationException(
                            "The processing checkpoint changed during commit recovery.");
                    }
                }

                await _checkpointStore.CommitAsync(commit, cancellationToken);
                return;
            }
            catch (Exception exception) when (
                !cancellationToken.IsCancellationRequested &&
                _readRetryPolicy is not null &&
                _readRetryPolicy.ShouldRetry(exception))
            {
                reconcile = true;
                await _readRetryPolicy.DelayAsync(exception, cancellationToken);
            }
        }
    }

    private async ValueTask RestoreCheckpointAsync(
        CancellationToken cancellationToken)
    {
        if (_checkpointRestored)
        {
            return;
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                _checkpoint = await _checkpointStore.ReadCheckpointAsync(
                    _processor.ProcessorId, _streamId, cancellationToken);
                _checkpointRestored = true;
                return;
            }
            catch (Exception exception) when (
                !cancellationToken.IsCancellationRequested &&
                _readRetryPolicy is not null &&
                _readRetryPolicy.ShouldRetry(exception))
            {
                await _readRetryPolicy.DelayAsync(exception, cancellationToken);
            }
        }
    }
}
