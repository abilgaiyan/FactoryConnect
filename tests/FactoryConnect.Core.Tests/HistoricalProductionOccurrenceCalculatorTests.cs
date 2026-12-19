using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class HistoricalProductionOccurrenceCalculatorTests
{
    [Theory]
    [InlineData(100, 80, 80, 20)]
    [InlineData(100, 100, 100, 0)]
    [InlineData(100, 125, 125, 0)]
    [InlineData(100, 0, 0, 100)]
    [InlineData(200, 50, 25, 150)]
    public void CalculatesAcceptedTargetAttainment(
        int planned, int actual, int percent, int shortfall)
    {
        var evidence = CreateEvidence(planned, actual);

        var report =
            HistoricalProductionOccurrenceCalculator.Calculate(evidence);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated,
            report.Result.Status);

        Assert.Null(report.Result.Reason);
        Assert.Equal((decimal)planned, report.Result.PlannedQuantity);
        Assert.Equal((long)actual, report.Result.AcceptedQuantity);
        Assert.Equal((decimal)percent, report.Result.AttainmentPercent);
        Assert.Equal((decimal)shortfall, report.Result.Shortfall);
        Assert.Equal("pieces", report.Result.QuantityUnit);
        Assert.Equal(1, report.Result.ScheduledOccurrences);
        Assert.Equal(1, report.Result.QualifiedOccurrences);
        Assert.Equal(evidence.TargetRevisions[0].TargetRevisionId,
            report.TargetRevisionId);
        Assert.Equal(evidence.AcceptedProduction!.PublicationId,
            report.AcceptedPublicationId);
    }

    [Fact]
    public void PreservesFractionalPlanningTarget()
    {
        var evidence = CreateEvidence(12.5m, 10);

        var report =
            HistoricalProductionOccurrenceCalculator.Calculate(evidence);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated,
            report.Result.Status);

        Assert.Equal(12.5m, report.Result.PlannedQuantity);
        Assert.Equal(10L, report.Result.AcceptedQuantity);
        Assert.Equal(80m, report.Result.AttainmentPercent);
        Assert.Equal(2.5m, report.Result.Shortfall);
    }

    [Fact]
    public void SelectsLatestRevisionRegardlessOfInputOrder()
    {
        var evidence = CreateEvidence(100, 100);
        var first = evidence.TargetRevisions[0];

        var second = first with
        {
            TargetRevisionId = Guid.NewGuid(),
            RevisionNumber = 2,
            TargetQuantity = 125
        };

        var third = first with
        {
            TargetRevisionId = Guid.NewGuid(),
            RevisionNumber = 3,
            TargetQuantity = 200
        };

        var report =
            HistoricalProductionOccurrenceCalculator.Calculate(
                evidence with
                {
                    TargetRevisions = [third, first, second]
                });

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated,
            report.Result.Status);

        Assert.Equal(third.TargetRevisionId, report.TargetRevisionId);
        Assert.Equal(3, report.TargetRevisionNumber);
        Assert.Equal(200m, report.Result.PlannedQuantity);
        Assert.Equal(50m, report.Result.AttainmentPercent);
    }

    [Theory]
    [InlineData("missing-target", "TargetMissing")]
    [InlineData("missing-accepted", "AcceptedProductionMissing")]
    [InlineData("duplicate-id", "ConflictingTargetRevisions")]
    [InlineData("duplicate-number", "ConflictingTargetRevisions")]
    [InlineData("empty-revision-id", "TargetRevisionInvalid")]
    [InlineData("invalid-revision-number", "TargetRevisionInvalid")]
    [InlineData("foreign-target-machine", "ShiftOccurrenceMismatch")]
    [InlineData("foreign-target-assignment", "ShiftOccurrenceMismatch")]
    [InlineData("foreign-target-shift", "ShiftOccurrenceMismatch")]
    [InlineData("foreign-target-start", "ShiftOccurrenceMismatch")]
    [InlineData("foreign-target-end", "ShiftOccurrenceMismatch")]
    [InlineData("foreign-accepted-machine", "ShiftOccurrenceMismatch")]
    [InlineData("foreign-accepted-assignment", "ShiftOccurrenceMismatch")]
    [InlineData("foreign-accepted-shift", "ShiftOccurrenceMismatch")]
    [InlineData("foreign-accepted-start", "ShiftOccurrenceMismatch")]
    [InlineData("foreign-accepted-end", "ShiftOccurrenceMismatch")]
    [InlineData("different-order", "ProductionContextMismatch")]
    [InlineData("different-part", "ProductionContextMismatch")]
    [InlineData("different-operation", "ProductionContextMismatch")]
    [InlineData("different-unit", "QuantityUnitMismatch")]
    [InlineData("empty-unit", "QuantityUnitMismatch")]
    [InlineData("incomplete-coverage", "ProductionCoverageNotComplete")]
    [InlineData("conflicted-coverage", "ProductionCoverageNotComplete")]
    [InlineData("empty-publication", "AcceptedPublicationMissing")]
    [InlineData("negative-actual", "AcceptedQuantityInvalid")]
    [InlineData("unsafe-actual", "AcceptedQuantityInvalid")]
    [InlineData("zero-target", "TargetNotPositive")]
    [InlineData("negative-target", "TargetNotPositive")]
    public void RejectsMissingOrContradictoryEvidence(
        string scenario, string expectedReason)
    {
        var evidence = CreateEvidence(100, 80);
        var target = evidence.TargetRevisions[0];
        var accepted = evidence.AcceptedProduction!;

        evidence = scenario switch
        {
            "missing-target" => evidence with
            {
                TargetRevisions = []
            },
            "missing-accepted" => evidence with
            {
                AcceptedProduction = null
            },
            "duplicate-id" => evidence with
            {
                TargetRevisions =
                [
                    target,
                    target with { RevisionNumber = 2 }
                ]
            },
            "duplicate-number" => evidence with
            {
                TargetRevisions =
                [
                    target,
                    target with { TargetRevisionId = Guid.NewGuid() }
                ]
            },
            "empty-revision-id" => WithTarget(
                evidence, target with { TargetRevisionId = Guid.Empty }),
            "invalid-revision-number" => WithTarget(
                evidence, target with { RevisionNumber = 0 }),
            "foreign-target-machine" => WithTarget(
                evidence, target with { MachineId = new MachineId(Guid.NewGuid()) }),
            "foreign-target-assignment" => WithTarget(
                evidence, target with { AssignmentId = "other" }),
            "foreign-target-shift" => WithTarget(
                evidence, target with { ShiftId = "other" }),
            "foreign-target-start" => WithTarget(
                evidence, target with { StartsAtUtc = target.StartsAtUtc.AddMinutes(1) }),
            "foreign-target-end" => WithTarget(
                evidence, target with { EndsAtUtc = target.EndsAtUtc.AddMinutes(1) }),
            "foreign-accepted-machine" => evidence with
            {
                AcceptedProduction = accepted with
                {
                    MachineId = new MachineId(Guid.NewGuid())
                }
            },
            "foreign-accepted-assignment" => evidence with
            {
                AcceptedProduction = accepted with { AssignmentId = "other" }
            },
            "foreign-accepted-shift" => evidence with
            {
                AcceptedProduction = accepted with { ShiftId = "other" }
            },
            "foreign-accepted-start" => evidence with
            {
                AcceptedProduction = accepted with
                {
                    StartsAtUtc = accepted.StartsAtUtc.AddMinutes(1)
                }
            },
            "foreign-accepted-end" => evidence with
            {
                AcceptedProduction = accepted with
                {
                    EndsAtUtc = accepted.EndsAtUtc.AddMinutes(1)
                }
            },
            "different-order" => evidence with
            {
                AcceptedProduction = accepted with { ProductionOrder = "OTHER" }
            },
            "different-part" => evidence with
            {
                AcceptedProduction = accepted with { PartNumber = "OTHER" }
            },
            "different-operation" => evidence with
            {
                AcceptedProduction = accepted with { Operation = "OTHER" }
            },
            "different-unit" => evidence with
            {
                AcceptedProduction = accepted with { QuantityUnit = "kg" }
            },
            "empty-unit" => WithTarget(
                evidence, target with { QuantityUnit = " " }),
            "incomplete-coverage" => evidence with
            {
                AcceptedProduction = accepted with { Coverage = "Incomplete" }
            },
            "conflicted-coverage" => evidence with
            {
                AcceptedProduction = accepted with { Coverage = "Conflicted" }
            },
            "empty-publication" => evidence with
            {
                AcceptedProduction = accepted with { PublicationId = Guid.Empty }
            },
            "negative-actual" => evidence with
            {
                AcceptedProduction = accepted with { AcceptedQuantity = -1 }
            },
            "unsafe-actual" => evidence with
            {
                AcceptedProduction = accepted with
                {
                    AcceptedQuantity = 9007199254740992L
                }
            },
            "zero-target" => WithTarget(
                evidence, target with { TargetQuantity = 0 }),
            "negative-target" => WithTarget(
                evidence, target with { TargetQuantity = -1 }),
            _ => throw new ArgumentException("Unknown scenario.", nameof(scenario))
        };

        var report =
            HistoricalProductionOccurrenceCalculator.Calculate(evidence);

        AssertUnavailable(report.Result, expectedReason);
    }

    [Fact]
    public void RejectsContradictoryOlderRevisionEvenWithValidHead()
    {
        var evidence = CreateEvidence(100, 80);
        var head = evidence.TargetRevisions[0] with
        {
            RevisionNumber = 2
        };

        var older = head with
        {
            TargetRevisionId = Guid.NewGuid(),
            RevisionNumber = 1,
            ShiftId = "foreign-shift"
        };

        var report =
            HistoricalProductionOccurrenceCalculator.Calculate(
                evidence with { TargetRevisions = [head, older] });

        AssertUnavailable(report.Result, "ShiftOccurrenceMismatch");
    }

    [Fact]
    public void NormalizesQuantityUnitCaseAndWhitespace()
    {
        var evidence = CreateEvidence(100, 80);

        evidence = evidence with
        {
            TargetRevisions =
            [
                evidence.TargetRevisions[0] with
                {
                    QuantityUnit = " PIECES "
                }
            ],
            AcceptedProduction = evidence.AcceptedProduction! with
            {
                QuantityUnit = " pieces "
            }
        };

        var report =
            HistoricalProductionOccurrenceCalculator.Calculate(evidence);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated,
            report.Result.Status);

        Assert.Equal("pieces", report.Result.QuantityUnit);
        Assert.Equal(80m, report.Result.AttainmentPercent);
    }

    [Fact]
    public void PreservesUnpartitionedProductionContext()
    {
        var evidence = CreateEvidence(100, 80);

        evidence = evidence with
        {
            TargetRevisions =
            [
                evidence.TargetRevisions[0] with
                {
                    ProductionOrder = null,
                    PartNumber = null,
                    Operation = null
                }
            ],
            AcceptedProduction = evidence.AcceptedProduction! with
            {
                ProductionOrder = null,
                PartNumber = null,
                Operation = null
            }
        };

        var report =
            HistoricalProductionOccurrenceCalculator.Calculate(evidence);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated,
            report.Result.Status);

        Assert.Equal(80m, report.Result.AttainmentPercent);
    }

    [Fact]
    public void ArithmeticOverflowRemainsUnavailable()
    {
        var evidence = CreateEvidence(
            0.0000000000000000000000000001m,
            9007199254740991L);

        var report =
            HistoricalProductionOccurrenceCalculator.Calculate(evidence);

        AssertUnavailable(report.Result, "AttainmentOverflow");
    }

    private static void AssertUnavailable(
        HistoricalProductionResult result, string reason)
    {
        Assert.Equal(
            HistoricalProductionResultStatus.Unavailable,
            result.Status);

        Assert.Equal(reason, result.Reason);
        Assert.Null(result.QuantityUnit);
        Assert.Null(result.PlannedQuantity);
        Assert.Null(result.AcceptedQuantity);
        Assert.Null(result.Shortfall);
        Assert.Null(result.AttainmentPercent);
        Assert.Equal(1, result.ScheduledOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
    }

    private static HistoricalProductionOccurrenceEvidence WithTarget(
        HistoricalProductionOccurrenceEvidence evidence,
        HistoricalProductionTargetEvidence target) =>
        evidence with { TargetRevisions = [target] };

    private static HistoricalProductionOccurrenceEvidence CreateEvidence(
        decimal planned, long actual)
    {
        var machine = new MachineId(Guid.NewGuid());
        var line = new ProductionLineId("line-1");
        var site = new SiteId("site");

        var start = new DateTimeOffset(
            2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

        var end = start.AddHours(8);

        var shift = new ShiftOccurrenceId(
            site,
            new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"),
            start,
            end);

        var day = new ProductionDayId(
            site, new DateOnly(2026, 12, 1));

        var ownership = new MachineShiftOccurrenceOwnership(
            machine, line, shift, day);

        var target = new HistoricalProductionTargetEvidence(
            Guid.NewGuid(),
            machine,
            "assignment",
            "shift",
            start,
            end,
            1,
            planned,
            "pieces",
            "WO-1",
            "PART-1",
            "OP-10");

        var accepted = new HistoricalProductionAcceptedEvidence(
            Guid.NewGuid(),
            machine,
            "assignment",
            "shift",
            start,
            end,
            actual,
            "pieces",
            "WO-1",
            "PART-1",
            "OP-10",
            "Complete");

        return new HistoricalProductionOccurrenceEvidence(
            ownership, [target], accepted);
    }
}
