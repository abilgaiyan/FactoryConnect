using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class SupervisorPublicationReplacementCandidateTests
{
    [Theory]
    [InlineData(460, 20)]
    [InlineData(500, 50)]
    [InlineData(480, 20)]
    [InlineData(0, 0)]
    public void AllowsNonAdditiveReplacementOperands(int good, int rejected)
    {
        var machine = Guid.NewGuid();
        var original = Original();
        var replacement = original with { PublicationId = Guid.NewGuid(),
            Position = new ObservationPosition(2), GoodQuantity = good, RejectedQuantity = rejected,
            IdealCycleSeconds = 45 };
        SupervisorPublicationReplacementCandidate.Validate(machine, machine, original, replacement,
            original.PublicationId, "Corrected declaration");
    }

    [Theory]
    [InlineData("machine")]
    [InlineData("head")]
    [InlineData("identity")]
    [InlineData("position")]
    [InlineData("shift")]
    [InlineData("assignment")]
    [InlineData("interval")]
    [InlineData("order")]
    [InlineData("part")]
    [InlineData("operation")]
    [InlineData("negative")]
    [InlineData("overflow")]
    [InlineData("cycle")]
    [InlineData("offset")]
    public void RejectsInvalidCandidate(string fault)
    {
        var machine = Guid.NewGuid();
        var original = Original();
        var replacement = original with { PublicationId = Guid.NewGuid(), Position = new ObservationPosition(2) };
        replacement = fault switch
        {
            "identity" => replacement with { PublicationId = original.PublicationId },
            "position" => replacement with { Position = original.Position },
            "shift" => replacement with { ShiftId = "other" },
            "assignment" => replacement with { AssignmentId = "other" },
            "interval" => replacement with { EndsAtUtc = original.EndsAtUtc.AddMinutes(1) },
            "order" => replacement with { ProductionOrder = "other" },
            "part" => replacement with { PartNumber = "other" },
            "operation" => replacement with { Operation = "other" },
            "negative" => replacement with { GoodQuantity = -1 },
            "overflow" => replacement with { GoodQuantity = int.MaxValue },
            "cycle" => replacement with { IdealCycleSeconds = 0 },
            "offset" => replacement with { StartsAtUtc = original.StartsAtUtc.ToOffset(TimeSpan.FromHours(1)) },
            _ => replacement
        };
        Assert.Throws<InvalidOperationException>(() => SupervisorPublicationReplacementCandidate.Validate(
            machine, fault == "machine" ? Guid.NewGuid() : machine, original, replacement,
            fault == "head" ? Guid.NewGuid() : original.PublicationId, "Correction"));
    }

    [Fact]
    public void RequiresReason()
    {
        var machine = Guid.NewGuid();
        var original = Original();
        var replacement = original with { PublicationId = Guid.NewGuid(), Position = new ObservationPosition(2) };
        Assert.Throws<ArgumentException>(() => SupervisorPublicationReplacementCandidate.Validate(
            machine, machine, original, replacement, original.PublicationId, " "));
    }

    [Fact]
    public void ReferenceTimeQualificationRequiresExactAuthorityRepresentation()
    {
        Assert.Equal(0m, SupervisorPublicationReplacementCandidate.RequireReferenceTimeRepresentable(0, 45m));
        Assert.Equal(21660.000480m, SupervisorPublicationReplacementCandidate.RequireReferenceTimeRepresentable(480, 45.125001m));
        Assert.Equal(99999999999999.999999m, SupervisorPublicationReplacementCandidate.RequireReferenceTimeRepresentable(1, 99999999999999.999999m));
        Assert.Throws<InvalidOperationException>(() =>
            SupervisorPublicationReplacementCandidate.RequireReferenceTimeRepresentable(0, 0.0000001m));
        Assert.Throws<InvalidOperationException>(() =>
            SupervisorPublicationReplacementCandidate.RequireReferenceTimeRepresentable(500, 0.0000001m));
        Assert.Throws<InvalidOperationException>(() =>
            SupervisorPublicationReplacementCandidate.RequireReferenceTimeRepresentable(1, 100000000000000m));
        Assert.Throws<InvalidOperationException>(() =>
            SupervisorPublicationReplacementCandidate.RequireReferenceTimeRepresentable(2, 50000000000000m));
    }

    private static SqlServerSupervisorPublicationSourceReader.Publication Original()
    {
        var start = new DateTimeOffset(2026, 10, 28, 2, 0, 0, TimeSpan.Zero);
        return new(new ObservationPosition(1), Guid.NewGuid(), "assignment", "shift",
            start, start.AddHours(8), "order", "part", "operation", 450, 50, 50);
    }
}
