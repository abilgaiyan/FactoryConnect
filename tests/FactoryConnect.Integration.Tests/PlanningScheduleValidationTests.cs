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
}
