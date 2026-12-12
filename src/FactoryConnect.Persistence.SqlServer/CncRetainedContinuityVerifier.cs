using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

// A sufficient proof for an unfiltered contiguous retained interval, not a
// general proof for device-filtered MTConnect streams. Sequence holes remain
// unqualified until durable acquisition response coverage can explain them.
public static class CncRetainedContinuityVerifier
{
    public static async ValueTask<bool> VerifyAsync(
        IDurableObservationReader reader, DurableMachineObservation previous,
        DurableMachineObservation current, int batchSize, int maxObservations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxObservations);
        if (previous.StreamId != current.StreamId || previous.InstanceId != current.InstanceId ||
            current.Position <= previous.Position || current.Sequence <= previous.Sequence ||
            current.Observation.Timestamp < previous.Observation.Timestamp)
            return false;
        var distance = current.Position.Value - previous.Position.Value;
        if (distance > (ulong)maxObservations || current.Sequence - previous.Sequence != distance)
            return false;

        var cursor = previous.Position;
        var sequence = previous.Sequence;
        while (cursor < current.Position)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var size = (int)Math.Min((ulong)batchSize, current.Position.Value - cursor.Value);
            var batch = await reader.ReadAsync(new ObservationReadRequest(previous.StreamId, cursor, size), cancellationToken);
            if (batch.StreamId != previous.StreamId || batch.Observations.Count == 0 ||
                batch.Observations.Count > size)
                return false;
            foreach (var observation in batch.Observations)
            {
                if (observation.StreamId != previous.StreamId || observation.InstanceId != previous.InstanceId ||
                    observation.Position.Value != cursor.Value + 1 || observation.Sequence != sequence + 1)
                    return false;
                cursor = observation.Position;
                sequence = observation.Sequence;
                if (cursor == current.Position)
                    return sequence == current.Sequence &&
                        observation.Observation == current.Observation;
            }
        }
        return false;
    }
}
