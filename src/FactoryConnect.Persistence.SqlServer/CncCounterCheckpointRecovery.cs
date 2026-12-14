using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

// Recover the exact counter observation referenced by a dedicated processor
// checkpoint. Never substitute the latest observation or a new baseline when
// the committed observation is unavailable. This reader performs no writes.
public static class CncCounterCheckpointRecovery
{
    public static async ValueTask<DurableMachineObservation?> ReadAsync(
        CncQuantityCounterBinding binding, ObservationProcessorId processorId,
        IObservationProcessingCheckpointStore checkpoints, IDurableObservationReader observations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(processorId);
        ArgumentNullException.ThrowIfNull(checkpoints);
        ArgumentNullException.ThrowIfNull(observations);
        var stream = new ObservationStreamId(new MachineId(binding.MachineId), binding.AcquisitionStreamKey);
        var checkpoint = await checkpoints.ReadCheckpointAsync(processorId, stream, cancellationToken);
        if (checkpoint is null)
            return null;
        if (checkpoint.ProcessorId != processorId || checkpoint.StreamId != stream)
            throw new InvalidOperationException("Counter checkpoint identity differs from the requested processor and stream.");

        var position = checkpoint.Position.Value;
        ObservationPosition? after = position == 1 ? null : new ObservationPosition(position - 1);
        var batch = await observations.ReadAsync(new ObservationReadRequest(stream, after, 1), cancellationToken);
        if (batch.StreamId != stream || batch.Observations.Count != 1 ||
            batch.Observations[0].Position != checkpoint.Position)
            throw new InvalidOperationException("The committed counter baseline is not available at its exact durable position.");

        var baseline = batch.Observations[0];
        _ = CncCounterDeltaEvaluator.Evaluate(binding, null, baseline, false);
        return baseline;
    }
}
