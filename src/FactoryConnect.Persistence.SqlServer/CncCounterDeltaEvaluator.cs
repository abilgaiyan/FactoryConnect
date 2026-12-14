using System.Globalization;
using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

public enum CncCounterDeltaDisposition
{
    Baseline, Increment, Unchanged, Reset, InvalidValue, ContinuityLost
}

public sealed record CncCounterDeltaResult(CncCounterDeltaDisposition Disposition, ulong CandidateIncrement);

// Pairwise diagnostic only. The caller must independently establish complete
// retained coverage and qualified identity. No production facts are emitted.
public static class CncCounterDeltaEvaluator
{
    public static CncCounterDeltaResult Evaluate(CncQuantityCounterBinding binding,
        DurableMachineObservation? previous, DurableMachineObservation current,
        bool continuityVerified)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(current);
        RequireIdentity(binding, current);
        if (previous is not null)
        {
            RequireIdentity(binding, previous);
            if (current.Position <= previous.Position)
                throw new ArgumentException("Counter observations must advance durable position.");
        }
        if (!TryValue(current.Observation, out var value))
            return new(CncCounterDeltaDisposition.InvalidValue, 0);
        if (previous is null)
            return new(CncCounterDeltaDisposition.Baseline, 0);
        if (!continuityVerified || previous.InstanceId != current.InstanceId ||
            current.Sequence <= previous.Sequence ||
            current.Observation.Timestamp < previous.Observation.Timestamp)
            return new(CncCounterDeltaDisposition.ContinuityLost, 0);
        if (!TryValue(previous.Observation, out var prior))
            return new(CncCounterDeltaDisposition.Baseline, 0);
        if (value < prior)
            return new(CncCounterDeltaDisposition.Reset, 0);
        return value == prior
            ? new(CncCounterDeltaDisposition.Unchanged, 0)
            : new(CncCounterDeltaDisposition.Increment, value - prior);
    }

    private static void RequireIdentity(CncQuantityCounterBinding binding, DurableMachineObservation item)
    {
        if (item.StreamId.MachineId.Value != binding.MachineId ||
            !string.Equals(item.StreamId.StreamKey, binding.AcquisitionStreamKey, StringComparison.Ordinal) ||
            !string.Equals(item.Observation.Source, binding.Source, StringComparison.Ordinal) ||
            !string.Equals(item.Observation.Address, binding.Address, StringComparison.Ordinal))
            throw new ArgumentException("Counter observation does not match its binding.");
    }

    private static bool TryValue(MachineObservation observation, out ulong value)
    {
        value = 0;
        if (observation.Quality != ObservationQuality.Good ||
            observation.Type is not (SignalType.Numeric or SignalType.Enumeration or SignalType.Counter))
            return false;
        switch (observation.Value)
        {
            case ulong number: value = number; return true;
            case long number when number >= 0: value = (ulong)number; return true;
            case int number when number >= 0: value = (ulong)number; return true;
            case decimal number when number >= 0 && number <= ulong.MaxValue && decimal.Truncate(number) == number:
                value = (ulong)number; return true;
            case string text:
                return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
            default: return false;
        }
    }
}
