using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

// Domain identities are retained verbatim, independently of organization master GUIDs.
public sealed record RuntimeShiftAssignment(string AssignmentId, string CompanyId, string SiteId,
    string? ProductionLineId, string TimeZoneId, string ShiftId, string Name,
    TimeOnly StartsAtLocal, TimeOnly EndsAtLocal, int StartDayOffset,
    DayOfWeek[] ActiveDays, DateOnly EffectiveFrom, DateOnly? EffectiveTo)
{
    public ShiftScheduleAssignment ToDomain()
    {
        var assignment = new ShiftScheduleAssignment
        {
            Id = new(AssignmentId), CompanyId = new(CompanyId), SiteId = new(SiteId),
            ProductionLineId = ProductionLineId is null ? null : new ProductionLineId(ProductionLineId),
            TimeZoneId = new(TimeZoneId), ShiftId = new(ShiftId), Name = Name,
            StartsAtLocal = StartsAtLocal, EndsAtLocal = EndsAtLocal, StartDayOffset = StartDayOffset,
            ActiveDays = PlanningRuntimeSnapshot.ValidateDays(ActiveDays),
            EffectiveFrom = EffectiveFrom, EffectiveTo = EffectiveTo
        };
        assignment.Validate();
        _ = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        return assignment;
    }
}

public sealed record RuntimePlannedWindow(TimeOnly StartsAtLocal, TimeOnly EndsAtLocal, int? StartDayOffset)
{
    public PlannedProductionWindow ToDomain()
    {
        var window = new PlannedProductionWindow { StartsAtLocal = StartsAtLocal, EndsAtLocal = EndsAtLocal };
        if (StartDayOffset is { } offset)
            window = window with { StartDayOffset = offset };
        window.Validate();
        return window;
    }
}

public sealed record RuntimePlannedAssignment(string AssignmentId, string CompanyId, string SiteId,
    string? ProductionLineId, string TimeZoneId, DayOfWeek[] ActiveDays,
    DateOnly EffectiveFrom, DateOnly? EffectiveTo,
    RuntimePlannedWindow[] PlannedWindows, RuntimePlannedWindow[] BreakWindows)
{
    public PlannedProductionScheduleAssignment ToDomain()
    {
        ArgumentNullException.ThrowIfNull(PlannedWindows);
        ArgumentNullException.ThrowIfNull(BreakWindows);
        if (PlannedWindows.Length == 0)
            throw new ArgumentException("At least one planned window is required.");
        var assignment = new PlannedProductionScheduleAssignment
        {
            Id = new(AssignmentId), CompanyId = new(CompanyId), SiteId = new(SiteId),
            ProductionLineId = ProductionLineId is null ? null : new ProductionLineId(ProductionLineId),
            TimeZoneId = new(TimeZoneId), ActiveDays = PlanningRuntimeSnapshot.ValidateDays(ActiveDays),
            EffectiveFrom = EffectiveFrom, EffectiveTo = EffectiveTo,
            PlannedWindows = PlannedWindows.Select(window => window.ToDomain()).ToArray(),
            BreakWindows = BreakWindows.Select(window => window.ToDomain()).ToArray()
        };
        assignment.Validate();
        _ = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        return assignment;
    }
}

// Independent assignment collections preserve original planned-window and break ownership.
// Persistence, organization identity mapping and cross-assignment validation follow separately.
public sealed record PlanningRuntimeSnapshot(RuntimeShiftAssignment[] Shifts, RuntimePlannedAssignment[] Planned)
{
    internal static HashSet<DayOfWeek> ValidateDays(DayOfWeek[] days)
    {
        ArgumentNullException.ThrowIfNull(days);
        var unique = days.ToHashSet();
        if (unique.Count == 0 || unique.Count != days.Length || unique.Any(day => !Enum.IsDefined(day)))
            throw new ArgumentException("Active weekdays must be nonempty, valid and unique.");
        return unique;
    }
}
