namespace FactoryConnect.Core.Metrics;

public sealed record AvailabilityLossOperands(decimal PlannedSeconds, decimal RunningSeconds);
public sealed record AvailabilityLossResult(decimal? PlannedSeconds, decimal? RunningSeconds,
    decimal? NonRunningPlannedSeconds, decimal? LossRatio);

public static class AvailabilityLossCalculator
{
    public static AvailabilityLossResult Calculate(IReadOnlyList<AvailabilityLossOperands?> occurrences)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        if (occurrences.Count == 0 || occurrences.Any(x => x is null ||
            x.RunningSeconds < 0 || x.PlannedSeconds < x.RunningSeconds))
            return new(null, null, null, null);
        var planned = occurrences.Sum(x => x!.PlannedSeconds);
        var running = occurrences.Sum(x => x!.RunningSeconds);
        var loss = planned - running;
        return new(planned, running, loss,
            planned == 0 ? null : Math.Round(loss / planned, 8, MidpointRounding.ToEven));
    }
}
