using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Composes qualified inputs for one shift. The caller must establish complete,
/// revision-consistent activity and calendar coverage and approved decision provenance.</summary>
public static class ShiftDowntimeReconciliation
{
    public static DowntimeReconciliationResult? Calculate(
        Guid machineId, ObservationStreamId stream, ObservationProcessorId processor,
        ObservationPosition evaluatedThrough, DateTimeOffset shiftStart, DateTimeOffset shiftEnd,
        IReadOnlyList<PlannedProductionInterval> planned,
        IReadOnlyList<DurableMachineActivityPeriod> activity,
        IReadOnlyList<ApprovedDowntimeCandidate> approved,
        AvailabilityLossOperands published)
    {
        ArgumentNullException.ThrowIfNull(published);
        var stops = ApprovedDowntimeActivityQualifier.Qualify(machineId,stream,processor,
            evaluatedThrough,activity,approved);
        if (stops is null || !DowntimeShiftCoverage.IsComplete(shiftStart,shiftEnd,planned,activity) ||
            published.RunningSeconds < 0 ||
            published.PlannedSeconds < published.RunningSeconds)
            return null;
        // Unknown activity is not evidence of downtime. Idle remains unclassified unless
        // the existing eligibility contract permits a verified explanation.
        var nonRunning = activity.Where(x => x.Period.State is MachineState.Stopped or
            MachineState.Fault or MachineState.Offline or MachineState.Idle)
            .Select(x => new LossInterval(x.Period.StartedAt,x.Period.EndedAt)).ToArray();
        var lossSeconds = published.PlannedSeconds - published.RunningSeconds;
        var loss = DowntimeCalendarIntersection.Calculate(shiftStart,shiftEnd,planned,
            nonRunning,published.PlannedSeconds,lossSeconds);
        return loss is null ? null : DowntimeReconciliation.Calculate(loss,stops,lossSeconds);
    }
}
