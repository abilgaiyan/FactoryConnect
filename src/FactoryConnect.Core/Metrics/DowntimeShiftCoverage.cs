using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public static class DowntimeShiftCoverage
{
    public static bool IsComplete(DateTimeOffset shiftStart, DateTimeOffset shiftEnd,
        IReadOnlyList<PlannedProductionInterval> planned,
        IReadOnlyList<DurableMachineActivityPeriod> activity)
    {
        var periods = activity.Select(x => x.Period).OrderBy(x => x.StartedAt).ToArray();
        foreach (var window in planned)
        {
            var start = window.StartsAtUtc > shiftStart ? window.StartsAtUtc : shiftStart;
            var end = window.EndsAtUtc < shiftEnd ? window.EndsAtUtc : shiftEnd;
            if (start >= end) continue;
            var cursor = start;
            foreach (var period in periods)
            {
                if (period.EndedAt <= start || period.StartedAt >= end ||
                    period.StartedAt == period.EndedAt) continue;
                var a = period.StartedAt > start ? period.StartedAt : start;
                var b = period.EndedAt < end ? period.EndedAt : end;
                if (a != cursor || b <= a || period.State is not (MachineState.Running or
                    MachineState.Idle or MachineState.Stopped or MachineState.Fault or MachineState.Offline))
                    return false;
                cursor = b;
            }
            if (cursor != end) return false;
        }
        return true;
    }
}
