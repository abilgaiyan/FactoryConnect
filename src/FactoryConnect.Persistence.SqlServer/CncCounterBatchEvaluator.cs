using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record CncCounterBatchCandidate(ObservationPosition Position, CncCounterDeltaResult Delta);

public sealed record CncCounterBatchResult(
    DurableMachineObservation? LastCounterObservation,
    IReadOnlyList<CncCounterBatchCandidate> Candidates);

// Pure bounded evaluation. The caller must supply independently verified continuity
// for each pair, including the pair spanning a batch boundary. Neither the returned
// baseline nor candidates constitute a committed checkpoint or admitted quantity.
public static class CncCounterBatchEvaluator
{
    public static CncCounterBatchResult Evaluate(CncQuantityCounterBinding binding,
        DurableMachineObservation? baseline,
        IReadOnlyList<DurableMachineObservation> observations,
        Func<DurableMachineObservation, DurableMachineObservation, bool> continuityVerified)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(observations);
        ArgumentNullException.ThrowIfNull(continuityVerified);
        if (baseline is not null)
            _ = CncCounterDeltaEvaluator.Evaluate(binding, null, baseline, false);

        var candidates = new List<CncCounterBatchCandidate>(observations.Count);
        var previous = baseline;
        foreach (var observation in observations)
        {
            // Validate identity and ordering before consulting external coverage.
            _ = CncCounterDeltaEvaluator.Evaluate(binding, previous, observation, false);
            var verified = previous is not null && continuityVerified(previous, observation);
            var delta = CncCounterDeltaEvaluator.Evaluate(binding, previous, observation, verified);
            candidates.Add(new CncCounterBatchCandidate(observation.Position, delta));
            // Retain even invalid values: the next valid reading must establish a
            // new baseline rather than bridge across an invalid observation.
            previous = observation;
        }
        return new CncCounterBatchResult(previous, candidates.AsReadOnly());
    }
}
