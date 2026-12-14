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

    [Fact]
    public void GajraSharedOrganizationLinePreservesHistoricalSchedulesAndBreaks()
    {
        var company = Guid.Parse("93e3762f-82c3-41ad-8d86-12e0d9ade8dd");
        var site = Guid.Parse("5a659ad2-df76-44a1-90a6-b1da6381fb7d");
        var line = Guid.Parse("42baceb6-a987-4237-a95f-261d1cfc6ce8");
        const string domainCompany = "85beab0d-29fe-4964-9112-679d72d77d69";
        const string domainSite = "c697c1a0-43b1-4aa7-9233-64344788cdf7";
        const string gg = "9b6fd59e-8e0f-40c7-9c9a-b64c90405bb1";
        const string moxa = "6b29db4d-c43d-4002-bc1f-06351e83af1a";
        var days = Enum.GetValues<DayOfWeek>();
        var transition = new DateOnly(2026, 10, 22);
        var moxaStart = new DateOnly(2026, 10, 25);
        RuntimeShiftAssignment MakeShift(string prefix, string scope, int number, TimeOnly start,
            TimeOnly end, int offset, DateOnly from, DateOnly? to = null, string suffix = "") =>
            new(prefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + suffix,
                domainCompany, domainSite, scope, "India Standard Time",
                "SHIFT-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "Shift " + number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                start, end, offset, days, from, to);
        RuntimeShiftAssignment[] shifts =
        [
            MakeShift("DEWAS-SR-GG003-SCHEDULE-SHIFT-", gg, 1, new(6, 0), new(14, 0), 0, new(2026, 10, 15), transition),
            MakeShift("DEWAS-SR-GG003-SCHEDULE-SHIFT-", gg, 2, new(14, 0), new(22, 0), 0, new(2026, 10, 15), transition),
            MakeShift("DEWAS-SR-GG003-SCHEDULE-SHIFT-", gg, 3, new(22, 0), new(6, 0), 0, new(2026, 10, 15), transition),
            MakeShift("DEWAS-SR-GG003-0730-SHIFT-", gg, 1, new(7, 30), new(16, 0), 0, transition),
            MakeShift("DEWAS-SR-GG003-0730-SHIFT-", gg, 2, new(16, 0), new(0, 0), 0, transition),
            MakeShift("DEWAS-SR-GG003-0730-SHIFT-", gg, 3, new(0, 0), new(7, 30), 1, transition),
            MakeShift("DEWAS-SR-MOXA001-SHIFT-", moxa, 1, new(7, 30), new(16, 0), 0, moxaStart, suffix: "-20261025"),
            MakeShift("DEWAS-SR-MOXA001-SHIFT-", moxa, 2, new(16, 0), new(0, 0), 0, moxaStart, suffix: "-20261025"),
            MakeShift("DEWAS-SR-MOXA001-SHIFT-", moxa, 3, new(0, 0), new(7, 30), 1, moxaStart, suffix: "-20261025")
        ];
        RuntimePlannedWindow[] windows = [new(new(7, 30), new(16, 0), 0),
            new(new(16, 0), new(0, 0), 0), new(new(0, 0), new(7, 30), 1)];
        RuntimePlannedAssignment[] planned =
        [
            new("DEWAS-SR-GG003-PLANNED-0730-20261022", domainCompany, domainSite, gg,
                "India Standard Time", days, transition, null, windows, []),
            new("DEWAS-SR-MOXA001-PLANNED-20261025", domainCompany, domainSite, moxa,
                "India Standard Time", days, moxaStart, null, windows,
                [new(new(11, 30), new(12, 0), 0), new(new(20, 0), new(20, 30), 0),
                 new(new(3, 30), new(4, 0), 1)])
        ];
        var payload = new PlanningRuntimeSnapshotPayload(1, site, company, domainSite, domainCompany,
            [new(line, gg), new(line, moxa)], new(shifts, planned));
        var restored = PlanningRuntimeSnapshotPayload.Deserialize(payload.Serialize());
        Assert.Equal(new DateOnly(2026, 12, 13),
            FactoryConnect.Edge.EdgePlanningSnapshotLoader.ResolveBusinessDate(restored.Snapshot,
                new DateTimeOffset(2026, 12, 14, 1, 59, 59, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 12, 14),
            FactoryConnect.Edge.EdgePlanningSnapshotLoader.ResolveBusinessDate(restored.Snapshot,
                new DateTimeOffset(2026, 12, 14, 2, 0, 0, TimeSpan.Zero)));
        Assert.Equal(9, restored.Snapshot.Shifts.Length);
        Assert.Equal(restored.Lines[0].OrganizationLineId, restored.Lines[1].OrganizationLineId);
        Assert.Equal(shifts.Select(item => item.AssignmentId), restored.Snapshot.Shifts.Select(item => item.AssignmentId));
        Assert.Empty(restored.Snapshot.Planned[0].BreakWindows);
        Assert.Equal(3, restored.Snapshot.Planned[1].BreakWindows.Length);
        Assert.Equal(1, restored.Snapshot.Planned[1].BreakWindows[2].StartDayOffset);
        Assert.False(restored.Snapshot.Shifts[0].ToDomain().IsEffectiveOn(transition));
        Assert.True(restored.Snapshot.Shifts[3].ToDomain().IsEffectiveOn(transition));
        Assert.Throws<ArgumentException>(() => (payload with { Lines = [new(line, gg), new(Guid.NewGuid(), gg)] }).Validate());
    }
}
