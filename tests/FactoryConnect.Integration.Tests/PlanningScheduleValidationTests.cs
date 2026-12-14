using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class PlanningScheduleValidationTests
{
    private static TimeOnly At(int hour, int minute = 0) => new(hour, minute);

    [Fact]
    public void AdjacentShiftsAndOvernightBreakAreValid()
    {
        PlanningScheduleValidation.Validate([
            new("Night", At(22), At(6), [new(At(23, 45), At(0, 15))]),
            new("Day", At(6), At(14), []),
            new("Evening", At(14), At(22), [])
        ]);
    }

    [Fact]
    public void OverlapAcrossMidnightIsRejected()
    {
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            new("Night", At(22), At(6), []), new("Day", At(5), At(14), [])
        ]));
    }

    [Fact]
    public void BreakOutsideShiftIsRejected()
    {
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            new("Night", At(22), At(6), [new(At(5), At(7))])
        ]));
    }

    [Fact]
    public void OverlappingBreaksAreRejected()
    {
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            new("Day", At(6), At(14), [new(At(8), At(9)), new(At(8, 30), At(10))])
        ]));
    }

    [Fact]
    public void ZeroDurationAndDuplicateNamesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            new("Day", At(6), At(6), [])
        ]));
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            new("Day", At(6), At(14), []), new(" day ", At(14), At(22), [])
        ]));
    }

    [Fact]
    public void IndependentLinesAndMachinesMayShareShiftNamesAndTimes()
    {
        var shift = new PlanningShiftDefinition("Day", At(6), At(14), []);
        PlanningScheduleValidation.Validate([
            shift with { ProductionLineId = Guid.NewGuid() },
            shift with { ProductionLineId = Guid.NewGuid() }
        ]);
        PlanningScheduleValidation.Validate([
            shift with { MachineId = Guid.NewGuid() },
            shift with { MachineId = Guid.NewGuid() }
        ]);
    }

    [Fact]
    public void SharedMachineLineAndSiteScopesRejectOverlaps()
    {
        var first = new PlanningShiftDefinition("Night", At(22), At(6), []);
        var second = new PlanningShiftDefinition("Morning", At(5), At(14), []);
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            first with { MachineId = id }, second with { MachineId = id }
        ]));
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            first with { ProductionLineId = id }, second with { ProductionLineId = id }
        ]));
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            first, second with { MachineId = id }
        ]));
    }

    [Fact]
    public void InvalidMetadataAndDuplicateAssignmentsAreRejected()
    {
        var shift = new PlanningShiftDefinition("Day", At(6), At(14), []);
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            shift with { ShiftId = Guid.Empty }
        ]));
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            shift with { TimeZoneId = "Invalid/FactoryConnectZone" }
        ]));
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            shift with { EffectiveFrom = new(2027, 2, 1), EffectiveTo = new(2027, 1, 1) }
        ]));
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            shift with { AssignmentId = id, MachineId = Guid.NewGuid() },
            shift with { AssignmentId = id, MachineId = Guid.NewGuid() }
        ]));
    }

    [Fact]
    public void GajraScheduleShapePreservesNineEffectiveDatedAssignments()
    {
        var firstLine = Guid.NewGuid();
        var secondLine = Guid.NewGuid();
        var oldStart = new DateOnly(2026, 10, 15);
        var transition = new DateOnly(2026, 10, 22);
        var secondStart = new DateOnly(2026, 10, 25);
        PlanningShiftDefinition Shift(string name, TimeOnly start, TimeOnly end, Guid line,
            DateOnly from, DateOnly? to = null, int offset = 0, PlanningBreakWindow[]? breaks = null) =>
            new(name, start, end, breaks ?? [])
            {
                ProductionLineId = line, EffectiveFrom = from, EffectiveTo = to,
                StartDayOffset = offset, TimeZoneId = "India Standard Time"
            };
        PlanningScheduleValidation.Validate([
            Shift("Shift 1", At(6), At(14), firstLine, oldStart, transition),
            Shift("Shift 2", At(14), At(22), firstLine, oldStart, transition),
            Shift("Shift 3", At(22), At(6), firstLine, oldStart, transition),
            Shift("Shift 1", At(7, 30), At(16), firstLine, transition),
            Shift("Shift 2", At(16), At(0), firstLine, transition),
            Shift("Shift 3", At(0), At(7, 30), firstLine, transition, offset: 1),
            Shift("Shift 1", At(7, 30), At(16), secondLine, secondStart, breaks: [new(At(11, 30), At(12)) { StartDayOffset = 0 }]),
            Shift("Shift 2", At(16), At(0), secondLine, secondStart, breaks: [new(At(20), At(20, 30)) { StartDayOffset = 0 }]),
            Shift("Shift 3", At(0), At(7, 30), secondLine, secondStart, offset: 1, breaks: [new(At(3, 30), At(4)) { StartDayOffset = 1 }])
        ]);
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            Shift("Night", At(22), At(8), firstLine, oldStart, transition),
            Shift("Morning", At(7, 30), At(16), firstLine, transition)
        ]));
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            Shift("Day", At(6), At(14), firstLine, transition, transition)
        ]));
    }

    [Fact]
    public void ExplicitOvernightBreakOffsetMustMatchLocalDay()
    {
        var window = new PlanningBreakWindow(At(1), At(1, 30)) { StartDayOffset = 1 };
        var shift = new PlanningShiftDefinition("Night", At(22), At(6), [window])
        {
            TimeZoneId = "UTC"
        };
        PlanningScheduleValidation.Validate([shift]);
        Assert.Throws<ArgumentException>(() => PlanningScheduleValidation.Validate([
            shift with { Breaks = [window with { StartDayOffset = 0 }] }
        ]));
    }
}
