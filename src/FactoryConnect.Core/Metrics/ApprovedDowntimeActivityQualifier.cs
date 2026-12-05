using FactoryConnect.Abstractions;
using FactoryConnect.Core.Machines;

namespace FactoryConnect.Core.Metrics;

public sealed record ApprovedDowntimeCandidate(Guid ExplanationId, Guid DecisionId,
    Guid MachineId, string StateProcessorId, long ObservationPosition,
    DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, string ReasonCode);

/// <summary>Qualifies a bounded set of approved explanations against one authoritative
/// machine activity stream and its evaluated frontier. Approval provenance is supplied by the caller.</summary>
public static class ApprovedDowntimeActivityQualifier
{
    public static IReadOnlyList<ApprovedStopInterval>? Qualify(
        Guid machineId, ObservationStreamId stream, ObservationProcessorId processor,
        ObservationPosition evaluatedThrough, IReadOnlyList<DurableMachineActivityPeriod> activity,
        IReadOnlyList<ApprovedDowntimeCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(candidates);
        if (machineId == Guid.Empty || candidates.Select(x => x.ExplanationId).Distinct().Count() != candidates.Count ||
            candidates.Select(x => x.DecisionId).Distinct().Count() != candidates.Count ||
            activity.Any(x => x.StreamId != stream || x.ProcessorId != processor ||
                x.Period.MachineId.Value != machineId || x.Position > evaluatedThrough) ||
            activity.Select(x => x.Position).Distinct().Count() != activity.Count)
            return null;
        var byPosition = activity.ToDictionary(x => x.Position.Value);
        var result = new List<ApprovedStopInterval>();
        foreach (var candidate in candidates)
        {
            if (candidate.ExplanationId == Guid.Empty || candidate.DecisionId == Guid.Empty ||
                candidate.MachineId != machineId || candidate.StateProcessorId != processor.Value ||
                candidate.ObservationPosition <= 0 || string.IsNullOrWhiteSpace(candidate.ReasonCode) ||
                !byPosition.TryGetValue((ulong)candidate.ObservationPosition, out var period) ||
                !SupervisorDowntimeExplanationEligibility.Matches(period, machineId, processor.Value,
                    candidate.ObservationPosition, candidate.StartsAtUtc, candidate.EndsAtUtc))
                return null;
            result.Add(new(candidate.StartsAtUtc,candidate.EndsAtUtc,candidate.ReasonCode));
        }
        return result;
    }
}
