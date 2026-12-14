using FactoryConnect.Abstractions;
using FactoryConnect.Core;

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
// Persistence and organization identity mapping follow separately.
public sealed record PlanningRuntimeSnapshot(RuntimeShiftAssignment[] Shifts, RuntimePlannedAssignment[] Planned)
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Shifts);
        ArgumentNullException.ThrowIfNull(Planned);
        if (Shifts.Length == 0 || Planned.Length == 0)
            throw new ArgumentException("Shift and planned production assignments are required.");

        var shifts = Shifts.Select(item => item.ToDomain()).ToArray();
        var planned = Planned.Select(item => item.ToDomain()).ToArray();
        _ = new InMemoryShiftScheduleReader(shifts);
        var reader = new InMemoryPlannedProductionScheduleReader(planned);

        foreach (var scope in planned.GroupBy(item => (item.SiteId, item.ProductionLineId)))
        {
            var ordered = scope.OrderBy(item => item.EffectiveFrom).ToArray();
            for (var index = 1; index < ordered.Length; index++)
            {
                var previous = ordered[index - 1];
                var current = ordered[index];
                if (previous.CompanyId != current.CompanyId ||
                    previous.EffectiveTo is not { } end || end > current.EffectiveFrom)
                    throw new InvalidOperationException("Conflicting planned production assignments share a site/line scope.");
            }
        }

        var resolver = new PlannedProductionIntervalResolver(reader);
        foreach (var assignment in planned)
        {
            _ = PlannedProductionBreakPlacement.Resolve(assignment.PlannedWindows, assignment.BreakWindows);
            if (assignment.ProductionLineId is not { } line)
                throw new ArgumentException("A planned production line is required for runtime compatibility.");
            ValidateBoundary(assignment.EffectiveFrom);
            if (assignment.EffectiveTo is { } end)
                ValidateBoundary(end);

            void ValidateBoundary(DateOnly boundary)
            {
                var from = DateOnly.FromDayNumber(Math.Max(DateOnly.MinValue.DayNumber, boundary.DayNumber - 7));
                var to = DateOnly.FromDayNumber(Math.Min(DateOnly.MaxValue.DayNumber, boundary.DayNumber + 8));
                _ = resolver.ResolveAsync(assignment.SiteId, line, from, to, CancellationToken.None)
                    .GetAwaiter().GetResult();
            }
        }
    }

    internal static HashSet<DayOfWeek> ValidateDays(DayOfWeek[] days)
    {
        ArgumentNullException.ThrowIfNull(days);
        var unique = days.ToHashSet();
        if (unique.Count == 0 || unique.Count != days.Length || unique.Any(day => !Enum.IsDefined(day)))
            throw new ArgumentException("Active weekdays must be nonempty, valid and unique.");
        return unique;
    }
}
