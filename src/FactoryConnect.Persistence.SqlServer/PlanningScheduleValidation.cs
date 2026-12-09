namespace FactoryConnect.Persistence.SqlServer;

public sealed record PlanningBreakWindow(TimeOnly Start, TimeOnly End)
{
    public int? StartDayOffset { get; init; }
}
public sealed record PlanningShiftDefinition(string Name, TimeOnly Start, TimeOnly End, IReadOnlyList<PlanningBreakWindow> Breaks)
{
    public Guid? ShiftId { get; init; }
    public Guid? AssignmentId { get; init; }
    public Guid? ProductionLineId { get; init; }
    public Guid? MachineId { get; init; }
    public string? TimeZoneId { get; init; }
    public DateOnly? EffectiveFrom { get; init; }
    public DateOnly? EffectiveTo { get; init; }
}

public static class PlanningScheduleValidation
{
    public static void Validate(IReadOnlyList<PlanningShiftDefinition> shifts)
    {
        ArgumentNullException.ThrowIfNull(shifts);
        if (shifts.Count == 0 || shifts.Count > 24)
            throw new ArgumentException("A schedule must contain between one and 24 shifts.", nameof(shifts));
        var validated = new List<PlanningShiftDefinition>();
        var assignments = new HashSet<Guid>();
        foreach (var shift in shifts)
        {
            if (shift is null || string.IsNullOrWhiteSpace(shift.Name) || shift.Name.Length > 100)
                throw new ArgumentException("Shift names must be nonempty and at most 100 characters.", nameof(shifts));
            if (shift.EffectiveFrom is { } from && shift.EffectiveTo is { } to && to < from)
                throw new ArgumentException("Effective date range is reversed.", nameof(shifts));
            if (shift.ShiftId == Guid.Empty || shift.AssignmentId == Guid.Empty ||
                shift.ProductionLineId == Guid.Empty || shift.MachineId == Guid.Empty)
                throw new ArgumentException("Schedule identities cannot be empty.", nameof(shifts));
            if (shift.AssignmentId is { } assignment && !assignments.Add(assignment))
                throw new ArgumentException("Assignment identities must be unique.", nameof(shifts));
            if (shift.TimeZoneId is { } zone && !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
                throw new ArgumentException("Unknown schedule time zone.", nameof(shifts));
            var start = Minute(shift.Start);
            var duration = Duration(start, Minute(shift.End));
            if (duration == 0)
                throw new ArgumentException("Shift start and end must differ.", nameof(shifts));
            foreach (var prior in validated)
            {
                if (!MayShareScope(prior, shift))
                    continue;
                // Until runtime precedence and effective-date semantics are verified,
                // overlapping scopes are conservatively checked across all dates.
                if (string.Equals(prior.Name.Trim(), shift.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Shift names must be unique within overlapping scopes.", nameof(shifts));
                if (prior.TimeZoneId != shift.TimeZoneId)
                    throw new ArgumentException("Overlapping scopes must use the same time zone.", nameof(shifts));
                var priorStart = Minute(prior.Start);
                var priorDuration = Duration(priorStart, Minute(prior.End));
                if (Duration(priorStart, start) < priorDuration || Duration(start, priorStart) < duration)
                    throw new ArgumentException("Shift windows overlap.", nameof(shifts));
            }
            validated.Add(shift);
            ArgumentNullException.ThrowIfNull(shift.Breaks);
            var breaks = new bool[duration];
            foreach (var window in shift.Breaks)
            {
                ArgumentNullException.ThrowIfNull(window);
                var offset = Duration(start, Minute(window.Start));
                var length = Duration(Minute(window.Start), Minute(window.End));
                if (window.StartDayOffset is { } dayOffset &&
                    (dayOffset is < 0 or > 1 || dayOffset * 1440 + Minute(window.Start) - start != offset))
                    throw new ArgumentException("Break day offset does not match the shift.", nameof(shifts));
                if (length == 0 || offset + length > duration)
                    throw new ArgumentException("Break must have positive duration and lie within its shift.", nameof(shifts));
                for (var i = offset; i < offset + length; i++)
                {
                    if (breaks[i])
                        throw new ArgumentException("Break windows overlap.", nameof(shifts));
                    breaks[i] = true;
                }
            }
        }
    }

    private static bool MayShareScope(PlanningShiftDefinition left, PlanningShiftDefinition right)
    {
        if (left.MachineId is { } leftMachine && right.MachineId is { } rightMachine)
            return leftMachine == rightMachine;
        if (left.MachineId is not null || right.MachineId is not null)
            return true; // Machine-to-line membership is not established by this payload.
        return left.ProductionLineId is null || right.ProductionLineId is null ||
            left.ProductionLineId == right.ProductionLineId;
    }

    private static int Minute(TimeOnly value)
    {
        if (value.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new ArgumentException("Schedule times must use whole minutes.");
        return value.Hour * 60 + value.Minute;
    }

    private static int Duration(int start, int end) => (end - start + 1440) % 1440;
}
