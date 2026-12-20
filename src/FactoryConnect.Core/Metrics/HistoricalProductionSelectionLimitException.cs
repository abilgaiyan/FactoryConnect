namespace FactoryConnect.Core.Metrics;

public sealed class HistoricalProductionSelectionLimitException
    : ArgumentException
{
    public const int MaximumOccurrences = 900;

    public HistoricalProductionSelectionLimitException(
        string parameterName)
        : base(
            "Select at most 900 shift occurrences.",
            parameterName)
    {
    }
}
