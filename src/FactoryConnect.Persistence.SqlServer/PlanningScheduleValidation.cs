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
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var occupied = new bool[1440];
        foreach (var shift in shifts)
        {
            if (shift is null || string.IsNullOrWhiteSpace(shift.Name) || shift.Name.Length > 100 || !names.Add(shift.Name.Trim()))
                throw new ArgumentException("Shift names must be nonempty and unique.", nameof(shifts));
            if (shift.EffectiveFrom is { } from && shift.EffectiveTo is { } to && to < from)
                throw new ArgumentException("Effective date range is reversed.", nameof(shifts));
            var start = Minute(shift.Start);
            var duration = Duration(start, Minute(shift.End));
            if (duration == 0)
                throw new ArgumentException("Shift start and end must differ.", nameof(shifts));
            for (var i = 0; i < duration; i++)
            {
                var minute = (start + i) % 1440;
                if (occupied[minute])
                    throw new ArgumentException("Shift windows overlap.", nameof(shifts));
                occupied[minute] = true;
            }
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

    private static int Minute(TimeOnly value)
    {
        if (value.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new ArgumentException("Schedule times must use whole minutes.");
        return value.Hour * 60 + value.Minute;
    }

    private static int Duration(int start, int end) => (end - start + 1440) % 1440;
}
