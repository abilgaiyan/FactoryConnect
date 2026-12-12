using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class PlanningRuntimeSnapshotTests
{
    private static readonly DateOnly Start = new(2027, 1, 1);
    private static readonly DateOnly End = new(2027, 2, 1);

    private static RuntimeShiftAssignment Shift() => new(
        "gajra-night-assignment", "company-a", "site-a", "line-a", "UTC",
        "night-shift", "Night", new(22, 0), new(6, 0), 1,
        [DayOfWeek.Monday, DayOfWeek.Tuesday], Start, End);

    [Fact]
    public void ShiftConversionPreservesCommissionedIdentityAndCalendar()
    {
        var shift = Shift().ToDomain();
        Assert.Equal("gajra-night-assignment", shift.Id.Value);
        Assert.Equal("company-a", shift.CompanyId.Value);
        Assert.Equal("site-a", shift.SiteId.Value);
        Assert.Equal("line-a", shift.ProductionLineId!.Value.Value);
        Assert.Equal("night-shift", shift.ShiftId.Value);
        Assert.Equal("UTC", shift.TimeZoneId.Value);
        Assert.Equal(1, shift.StartDayOffset);
        Assert.True(shift.IsOvernight);
        Assert.True(shift.ActiveDays.SetEquals([DayOfWeek.Monday, DayOfWeek.Tuesday]));
        Assert.True(shift.IsEffectiveOn(Start));
        Assert.True(shift.IsEffectiveOn(End.AddDays(-1)));
        Assert.False(shift.IsEffectiveOn(End));
        Assert.False(shift.IsEffectiveOn(Start.AddDays(-1)));
    }

    [Fact]
    public void PlannedAssignmentPreservesIndependentIdentityAndBreakOffsets()
    {
        var planned = new RuntimePlannedAssignment(
            "planned-night", "company-a", "site-a", "line-a", "UTC",
            [DayOfWeek.Monday], Start, End,
            [new(new(22, 0), new(6, 0), 0)],
            [new(new(23, 0), new(23, 15), null), new(new(1, 0), new(1, 30), 1)])
            .ToDomain();
        Assert.Equal("planned-night", planned.Id.Value);
        Assert.True(Assert.Single(planned.PlannedWindows).HasExplicitStartDayOffset);
        Assert.False(planned.BreakWindows[0].HasExplicitStartDayOffset);
        Assert.True(planned.BreakWindows[1].HasExplicitStartDayOffset);
        Assert.Equal(1, planned.BreakWindows[1].StartDayOffset);
        Assert.True(planned.ActiveDays.SetEquals([DayOfWeek.Monday]));
        Assert.False(planned.IsEffectiveOn(End));
    }

    private static RuntimePlannedAssignment Planned() => new(
        "planned-night", "company-a", "site-a", "line-a", "UTC",
        [DayOfWeek.Monday, DayOfWeek.Tuesday], Start, End,
        [new(new(22, 0), new(6, 0), 1)],
        [new(new(23, 0), new(23, 15), 1)]);

    [Fact]
    public void CompleteSnapshotAcceptsValidAssignments()
    {
        new PlanningRuntimeSnapshot([Shift()], [Planned()]).Validate();
    }

    [Fact]
    public void SnapshotRejectsMissingCollectionsAndDuplicatePlannedIdentity()
    {
        Assert.Throws<ArgumentException>(() => new PlanningRuntimeSnapshot([], [Planned()]).Validate());
        Assert.Throws<ArgumentException>(() => new PlanningRuntimeSnapshot([Shift()], []).Validate());
        Assert.Throws<InvalidOperationException>(() =>
            new PlanningRuntimeSnapshot([Shift()], [Planned(), Planned()]).Validate());
    }

    [Fact]
    public void SnapshotRejectsOverlappingPlannedAssignments()
    {
        var overlap = Planned() with { AssignmentId = "overlap", EffectiveFrom = Start.AddDays(1) };
        Assert.Throws<InvalidOperationException>(() =>
            new PlanningRuntimeSnapshot([Shift()], [Planned(), overlap]).Validate());
    }

    [Fact]
    public void SnapshotAcceptsAdjacentPlannedAssignmentBoundaries()
    {
        var successor = Planned() with { AssignmentId = "successor", EffectiveFrom = End, EffectiveTo = End.AddMonths(1) };
        new PlanningRuntimeSnapshot([Shift()], [Planned(), successor]).Validate();
    }

    [Fact]
    public void InvalidCalendarAndOffsetsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => (Shift() with { ActiveDays = [] }).ToDomain());
        Assert.Throws<ArgumentException>(() => (Shift() with { ActiveDays = [DayOfWeek.Monday, DayOfWeek.Monday] }).ToDomain());
        Assert.Throws<ArgumentException>(() => (Shift() with { ActiveDays = [(DayOfWeek)99] }).ToDomain());
        Assert.Throws<ArgumentException>(() => (Shift() with { EffectiveTo = Start }).ToDomain());
        Assert.Throws<ArgumentOutOfRangeException>(() => (Shift() with { StartDayOffset = 2 }).ToDomain());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuntimePlannedWindow(new(1, 0), new(2, 0), -1).ToDomain());
    }
}
