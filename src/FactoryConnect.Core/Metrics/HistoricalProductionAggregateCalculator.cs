namespace FactoryConnect.Core.Metrics;

public static class HistoricalProductionAggregateCalculator
{
    private const long MaxSafeInteger = 9007199254740991L;

    public static HistoricalProductionResult Calculate(
        IReadOnlyList<HistoricalProductionResult> results,
        bool rosterCovered,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        cancellationToken.ThrowIfCancellationRequested();

        var scheduled = 0;
        var qualified = 0;

        foreach (var result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(result);

            if (result.ScheduledOccurrences < 0 ||
                result.QualifiedOccurrences < 0 ||
                result.QualifiedOccurrences > result.ScheduledOccurrences)
                throw new InvalidOperationException(
                    "Invalid production occurrence counts.");

            scheduled = checked(scheduled + result.ScheduledOccurrences);
            qualified = checked(qualified + result.QualifiedOccurrences);
        }

        HistoricalProductionResult Unavailable(string reason) =>
            new(
                HistoricalProductionResultStatus.Unavailable,
                reason, null, null, null, null, null,
                scheduled, qualified);

        if (!rosterCovered)
            return Unavailable("MissingRosterCoverage");

        if (results.Count == 0)
            return Unavailable("NoOccurrences");

        string? unit = null;
        decimal planned = 0;
        long accepted = 0;
        var incomplete = false;
        var unitMismatch = false;

        try
        {
            foreach (var result in results)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (result.Status ==
                    HistoricalProductionResultStatus.Unscheduled)
                {
                    if (result.ScheduledOccurrences != 0 ||
                        result.QualifiedOccurrences != 0 ||
                        result.PlannedQuantity is not null ||
                        result.AcceptedQuantity is not null ||
                        result.QuantityUnit is not null ||
                        result.Shortfall is not null ||
                        result.AttainmentPercent is not null)
                        return Unavailable("InvalidQuantity");

                    continue;
                }

                if (result.Status ==
                    HistoricalProductionResultStatus.Unavailable)
                {
                    incomplete = true;
                    continue;
                }

                if (result.Status !=
                        HistoricalProductionResultStatus.Calculated ||
                    result.ScheduledOccurrences == 0 ||
                    result.QualifiedOccurrences !=
                        result.ScheduledOccurrences ||
                    result.PlannedQuantity is not decimal target ||
                    target <= 0 ||
                    result.AcceptedQuantity is not long actual ||
                    actual < 0 ||
                    actual > MaxSafeInteger ||
                    string.IsNullOrWhiteSpace(result.QuantityUnit))
                    return Unavailable("InvalidQuantity");

                var normalized =
                    result.QuantityUnit.Trim().ToLowerInvariant();

                if (unit is null)
                    unit = normalized;
                else if (!string.Equals(
                    unit, normalized, StringComparison.Ordinal))
                    unitMismatch = true;

                planned += target;
                accepted = checked(accepted + actual);
            }

            if (unitMismatch)
                return Unavailable("QuantityUnitMismatch");

            if (incomplete || qualified != scheduled)
                return Unavailable("IncompleteEvidence");

            if (scheduled == 0)
                return new HistoricalProductionResult(
                    HistoricalProductionResultStatus.Unscheduled,
                    null, null, null, null, null, null, 0, 0);

            if (planned <= 0 || unit is null)
                return Unavailable("InvalidQuantity");

            if (accepted > MaxSafeInteger)
                return Unavailable("QuantityOverflow");

            return new HistoricalProductionResult(
                HistoricalProductionResultStatus.Calculated,
                null,
                unit,
                planned,
                accepted,
                Math.Max(0m, planned - accepted),
                accepted / planned * 100m,
                scheduled,
                qualified);
        }
        catch (OverflowException)
        {
            return Unavailable("QuantityOverflow");
        }
    }
}
