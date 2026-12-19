using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class HistoricalProductionAggregateCalculatorTests
{
    [Fact]
    public void CalculatesWeightedAchievement()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 80), Calculated(300, 150)], true);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated, result.Status);
        Assert.Equal(400m, result.PlannedQuantity);
        Assert.Equal(230L, result.AcceptedQuantity);
        Assert.Equal(57.5m, result.AttainmentPercent);
        Assert.Equal(170m, result.Shortfall);
        Assert.Equal(2, result.ScheduledOccurrences);
        Assert.Equal(2, result.QualifiedOccurrences);
    }

    [Fact]
    public void RecalculatesShortfallFromTotalQuantities()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 150), Calculated(100, 50)], true);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated, result.Status);
        Assert.Equal(200m, result.PlannedQuantity);
        Assert.Equal(200L, result.AcceptedQuantity);
        Assert.Equal(100m, result.AttainmentPercent);
        Assert.Equal(0m, result.Shortfall);
    }

    [Fact]
    public void IncludesExplicitZeroProduction()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 0), Calculated(100, 100)], true);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated, result.Status);
        Assert.Equal(200m, result.PlannedQuantity);
        Assert.Equal(100L, result.AcceptedQuantity);
        Assert.Equal(50m, result.AttainmentPercent);
        Assert.Equal(2, result.QualifiedOccurrences);
    }

    [Fact]
    public void ExcludesUnscheduledDaysFromQuantityCalculation()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Unscheduled(), Calculated(100, 80), Unscheduled()], true);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated, result.Status);
        Assert.Equal(100m, result.PlannedQuantity);
        Assert.Equal(80L, result.AcceptedQuantity);
        Assert.Equal(80m, result.AttainmentPercent);
        Assert.Equal(1, result.ScheduledOccurrences);
        Assert.Equal(1, result.QualifiedOccurrences);
    }

    [Fact]
    public void AllUnscheduledDaysRemainUnscheduled()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Unscheduled(), Unscheduled()], true);

        Assert.Equal(
            HistoricalProductionResultStatus.Unscheduled, result.Status);
        Assert.Null(result.Reason);
        AssertNullQuantities(result);
        Assert.Equal(0, result.ScheduledOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
    }

    [Fact]
    public void MissingRosterPreventsPartialTotal()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 80), Unscheduled()], false);

        AssertUnavailable(result, "MissingRosterCoverage");
        Assert.Equal(1, result.ScheduledOccurrences);
        Assert.Equal(1, result.QualifiedOccurrences);
    }

    [Fact]
    public void MissingEvidencePreventsPartialTotal()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 80), Unavailable(), Unscheduled()], true);

        AssertUnavailable(result, "IncompleteEvidence");
        Assert.Equal(2, result.ScheduledOccurrences);
        Assert.Equal(1, result.QualifiedOccurrences);
    }

    [Fact]
    public void MissingEvidenceIsNotQuantityUnitMismatch()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Unavailable(), Calculated(100, 80)], true);

        AssertUnavailable(result, "IncompleteEvidence");
    }

    [Fact]
    public void RejectsIncompatibleQuantityUnits()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 80), Calculated(100, 50, "kg")], true);

        AssertUnavailable(result, "QuantityUnitMismatch");
    }

    [Fact]
    public void NormalizesQuantityUnits()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 80, " PIECES "),
             Calculated(100, 100, "pieces")], true);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated, result.Status);
        Assert.Equal("pieces", result.QuantityUnit);
        Assert.Equal(90m, result.AttainmentPercent);
    }

    [Fact]
    public void EmptyInputDoesNotEstablishUnscheduledCoverage()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [], true);

        AssertUnavailable(result, "NoOccurrences");
    }

    [Fact]
    public void EmptyInputWithoutCoverageRemainsMissing()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [], false);

        AssertUnavailable(result, "MissingRosterCoverage");
    }

    [Fact]
    public void RejectsUnsafeAggregateAcceptedQuantity()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 9007199254740991L),
             Calculated(100, 1)], true);

        AssertUnavailable(result, "QuantityOverflow");
    }

    [Fact]
    public void RejectsDecimalOverflow()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(decimal.MaxValue, 0),
             Calculated(decimal.MaxValue, 0)], true);

        AssertUnavailable(result, "QuantityOverflow");
    }

    [Fact]
    public void RejectsInvalidCalculatedQuantity()
    {
        var invalid = Calculated(100, 80) with
        {
            AcceptedQuantity = -1
        };

        var result = HistoricalProductionAggregateCalculator.Calculate(
            [invalid], true);

        AssertUnavailable(result, "InvalidQuantity");
    }

    [Fact]
    public void RejectsContradictoryUnscheduledResult()
    {
        var invalid = Unscheduled() with
        {
            AcceptedQuantity = 0
        };

        var result = HistoricalProductionAggregateCalculator.Calculate(
            [invalid], true);

        AssertUnavailable(result, "InvalidQuantity");
    }

    [Fact]
    public void RejectsInvalidOccurrenceCounts()
    {
        var invalid = Calculated(100, 80) with
        {
            QualifiedOccurrences = 2
        };

        Assert.Throws<InvalidOperationException>(() =>
            HistoricalProductionAggregateCalculator.Calculate(
                [invalid], true));
    }

    [Fact]
    public void NestedAggregationPreservesWeightedTotals()
    {
        var first = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 80), Calculated(300, 150)], true);

        var second = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(200, 200), Unscheduled()], true);

        var nested = HistoricalProductionAggregateCalculator.Calculate(
            [first, second], true);

        var direct = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 80), Calculated(300, 150),
             Calculated(200, 200), Unscheduled()], true);

        Assert.Equal(direct, nested);
        Assert.Equal(600m, nested.PlannedQuantity);
        Assert.Equal(430L, nested.AcceptedQuantity);
        Assert.Equal(3, nested.ScheduledOccurrences);
        Assert.Equal(3, nested.QualifiedOccurrences);
    }

    [Fact]
    public void PreservesAchievementAboveOneHundredPercent()
    {
        var result = HistoricalProductionAggregateCalculator.Calculate(
            [Calculated(100, 150), Calculated(100, 100)], true);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated, result.Status);
        Assert.Equal(125m, result.AttainmentPercent);
        Assert.Equal(0m, result.Shortfall);
    }

    [Fact]
    public void HonorsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            HistoricalProductionAggregateCalculator.Calculate(
                [Calculated(100, 80)], true, cancellation.Token));
    }

    private static HistoricalProductionResult Calculated(
        decimal planned, long accepted, string unit = "pieces") =>
        new(
            HistoricalProductionResultStatus.Calculated,
            null, unit, planned, accepted,
            Math.Max(0m, planned - accepted),
            accepted / planned * 100m, 1, 1);

    private static HistoricalProductionResult Unscheduled() =>
        new(
            HistoricalProductionResultStatus.Unscheduled,
            null, null, null, null, null, null, 0, 0);

    private static HistoricalProductionResult Unavailable() =>
        new(
            HistoricalProductionResultStatus.Unavailable,
            "TargetMissing", null, null, null, null, null, 1, 0);

    private static void AssertUnavailable(
        HistoricalProductionResult result, string reason)
    {
        Assert.Equal(
            HistoricalProductionResultStatus.Unavailable, result.Status);
        Assert.Equal(reason, result.Reason);
        AssertNullQuantities(result);
    }

    private static void AssertNullQuantities(
        HistoricalProductionResult result)
    {
        Assert.Null(result.QuantityUnit);
        Assert.Null(result.PlannedQuantity);
        Assert.Null(result.AcceptedQuantity);
        Assert.Null(result.Shortfall);
        Assert.Null(result.AttainmentPercent);
    }
}
