namespace FactoryConnect.Core.Metrics;

public static class HistoricalProductionOccurrenceCalculator
{
    private const long MaxSafeInteger = 9007199254740991L;

    public static HistoricalProductionOccurrenceReport Calculate(
        HistoricalProductionOccurrenceEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(evidence.Ownership);
        ArgumentNullException.ThrowIfNull(evidence.TargetRevisions);

        var ownership = evidence.Ownership;
        var shift = ownership.ShiftOccurrenceId;
        var accepted = evidence.AcceptedProduction;

        HistoricalProductionTargetEvidence? target = null;

        HistoricalProductionOccurrenceReport Unavailable(string reason) =>
            new(
                ownership,
                target?.TargetRevisionId,
                target?.RevisionNumber,
                accepted?.PublicationId,
                new HistoricalProductionResult(
                    HistoricalProductionResultStatus.Unavailable,
                    reason, null, null, null, null, null, 1, 0));

        var revisionIds = new HashSet<Guid>();
        var revisionNumbers = new HashSet<int>();

        foreach (var revision in evidence.TargetRevisions)
        {
            if (revision is null ||
                revision.TargetRevisionId == Guid.Empty ||
                revision.RevisionNumber < 1)
                return Unavailable("TargetRevisionInvalid");

            if (revision.MachineId != ownership.MachineId ||
                revision.AssignmentId != shift.ShiftScheduleAssignmentId.Value ||
                revision.ShiftId != shift.ShiftId.Value ||
                revision.StartsAtUtc != shift.StartsAtUtc ||
                revision.EndsAtUtc != shift.EndsAtUtc ||
                revision.StartsAtUtc.Offset != TimeSpan.Zero ||
                revision.EndsAtUtc.Offset != TimeSpan.Zero)
                return Unavailable("ShiftOccurrenceMismatch");

            if (!revisionIds.Add(revision.TargetRevisionId) ||
                !revisionNumbers.Add(revision.RevisionNumber))
                return Unavailable("ConflictingTargetRevisions");
        }

        target = evidence.TargetRevisions
            .OrderByDescending(static revision => revision.RevisionNumber)
            .FirstOrDefault();

        if (target is null)
            return Unavailable("TargetMissing");

        if (accepted is null)
            return Unavailable("AcceptedProductionMissing");

        if (accepted.PublicationId == Guid.Empty)
            return Unavailable("AcceptedPublicationMissing");

        if (accepted.Coverage != "Complete")
            return Unavailable("ProductionCoverageNotComplete");

        if (accepted.MachineId != ownership.MachineId ||
            accepted.AssignmentId != shift.ShiftScheduleAssignmentId.Value ||
            accepted.ShiftId != shift.ShiftId.Value ||
            accepted.StartsAtUtc != shift.StartsAtUtc ||
            accepted.EndsAtUtc != shift.EndsAtUtc ||
            accepted.StartsAtUtc.Offset != TimeSpan.Zero ||
            accepted.EndsAtUtc.Offset != TimeSpan.Zero)
            return Unavailable("ShiftOccurrenceMismatch");

        if (target.ProductionOrder != accepted.ProductionOrder ||
            target.PartNumber != accepted.PartNumber ||
            target.Operation != accepted.Operation)
            return Unavailable("ProductionContextMismatch");

        if (string.IsNullOrWhiteSpace(target.QuantityUnit) ||
            string.IsNullOrWhiteSpace(accepted.QuantityUnit) ||
            !string.Equals(
                target.QuantityUnit.Trim(),
                accepted.QuantityUnit.Trim(),
                StringComparison.OrdinalIgnoreCase))
            return Unavailable("QuantityUnitMismatch");

        if (accepted.AcceptedQuantity < 0 ||
            accepted.AcceptedQuantity > MaxSafeInteger)
            return Unavailable("AcceptedQuantityInvalid");

        if (target.TargetQuantity <= 0)
            return Unavailable("TargetNotPositive");

        try
        {
            var planned = target.TargetQuantity;
            var actual = accepted.AcceptedQuantity;
            var percent = actual / planned * 100m;
            var shortfall = Math.Max(0m, planned - actual);

            return new HistoricalProductionOccurrenceReport(
                ownership,
                target.TargetRevisionId,
                target.RevisionNumber,
                accepted.PublicationId,
                new HistoricalProductionResult(
                    HistoricalProductionResultStatus.Calculated,
                    null,
                    target.QuantityUnit.Trim().ToLowerInvariant(),
                    planned,
                    actual,
                    shortfall,
                    percent,
                    1,
                    1));
        }
        catch (OverflowException)
        {
            return Unavailable("AttainmentOverflow");
        }
    }
}
