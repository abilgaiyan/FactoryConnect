using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record CncQualifiedCounterPageResult(
    ObservationPosition? AcceptedThrough,
    int ProcessedCount,
    DurableMachineObservation? LastCounter,
    IReadOnlyList<CncCounterBatchCandidate> Candidates);

// Reader assembly seam: callers must recover the exact last counter at the
// committed raw frontier. This component never writes a checkpoint or facts.
public static class CncQualifiedCounterPage
{
    public static async ValueTask<CncQualifiedCounterPageResult> EvaluateAsync(
        CncQuantityCounterBinding binding, ObservationPosition? after,
        DurableMachineObservation? baseline, IReadOnlyList<DurableMachineObservation> page,
        int batchSize, Func<DurableMachineObservation, DurableMachineObservation, CancellationToken, ValueTask<bool>> qualify,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(qualify);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        if (page.Count > batchSize)
            throw new InvalidDataException("Raw counter page exceeds the requested bound.");
        if (baseline is not null)
        {
            if (after is null || baseline.Position > after)
                throw new InvalidDataException("Counter baseline exceeds the committed frontier.");
            _ = CncCounterDeltaEvaluator.Evaluate(binding, null, baseline, false);
        }

        var frontier = after;
        var previous = baseline;
        var candidates = new List<CncCounterBatchCandidate>();
        var processed = 0;
        foreach (var item in page)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(item);
            if (item.StreamId.MachineId.Value != binding.MachineId ||
                !string.Equals(item.StreamId.StreamKey, binding.AcquisitionStreamKey, StringComparison.Ordinal) ||
                item.Position.Value != checked((frontier?.Value ?? 0) + 1))
                throw new InvalidDataException("Raw counter page contains a foreign stream or nonconsecutive position.");

            if (string.Equals(item.Observation.Source, binding.Source, StringComparison.Ordinal) &&
                string.Equals(item.Observation.Address, binding.Address, StringComparison.Ordinal))
            {
                var verified = previous is not null && await qualify(previous, item, cancellationToken);
                if (previous is not null && !verified)
                    break;
                var delta = CncCounterDeltaEvaluator.Evaluate(binding, previous, item, verified);
                if (delta.Disposition is CncCounterDeltaDisposition.ContinuityLost or CncCounterDeltaDisposition.InvalidValue)
                    break;
                candidates.Add(new(item.Position, delta));
                previous = item;
            }

            frontier = item.Position;
            processed++;
        }
        return new(frontier, processed, previous, candidates.AsReadOnly());
    }
}
