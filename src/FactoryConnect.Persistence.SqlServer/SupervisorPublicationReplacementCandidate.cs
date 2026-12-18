namespace FactoryConnect.Persistence.SqlServer;

/// <summary>
/// Pure candidate validation only. Does not authorize, persist or activate a replacement.
/// The caller must independently establish current head, approval and canonical membership.
/// </summary>
public static class SupervisorPublicationReplacementCandidate
{
    public static void Validate(Guid machineId, Guid replacementMachineId,
        SqlServerSupervisorPublicationSourceReader.Publication predecessor,
        SqlServerSupervisorPublicationSourceReader.Publication replacement,
        Guid expectedPredecessorId, string reason)
    {
        ArgumentNullException.ThrowIfNull(predecessor);
        ArgumentNullException.ThrowIfNull(replacement);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (machineId == Guid.Empty || machineId != replacementMachineId ||
            expectedPredecessorId == Guid.Empty || predecessor.PublicationId != expectedPredecessorId ||
            replacement.PublicationId == Guid.Empty || replacement.PublicationId == predecessor.PublicationId ||
            replacement.Position.Value <= predecessor.Position.Value ||
            predecessor.AssignmentId != replacement.AssignmentId ||
            predecessor.ShiftId != replacement.ShiftId ||
            predecessor.StartsAtUtc != replacement.StartsAtUtc ||
            predecessor.EndsAtUtc != replacement.EndsAtUtc ||
            predecessor.ProductionOrder != replacement.ProductionOrder ||
            predecessor.PartNumber != replacement.PartNumber ||
            predecessor.Operation != replacement.Operation)
            throw new InvalidOperationException("Replacement must identify a distinct successor in the same production scope.");

        ValidateOperands(predecessor);
        ValidateOperands(replacement);
    }

    // Candidate storage retains up to 12 decimal places for audit, but the
    // existing approved standard and resolved outcome both use decimal(20,6).
    // Qualification must not silently round a cycle or overflow the outcome.
    internal static decimal RequireReferenceTimeRepresentable(int produced, decimal cycleSeconds)
    {
        const decimal exclusiveLimit = 100000000000000m;
        if (produced < 0 || cycleSeconds <= 0 || cycleSeconds >= exclusiveLimit ||
            decimal.Round(cycleSeconds, 6, MidpointRounding.ToZero) != cycleSeconds)
            throw new InvalidOperationException("Replacement cycle is outside the exact reference-time authority domain.");
        var idealSeconds = checked(produced * cycleSeconds);
        if (idealSeconds >= exclusiveLimit)
            throw new InvalidOperationException("Replacement ideal duration exceeds the exact reference-time authority domain.");
        return idealSeconds;
    }

    private static void ValidateOperands(SqlServerSupervisorPublicationSourceReader.Publication publication)
    {
        if (publication.StartsAtUtc.Offset != TimeSpan.Zero || publication.EndsAtUtc.Offset != TimeSpan.Zero ||
            publication.EndsAtUtc <= publication.StartsAtUtc ||
            string.IsNullOrWhiteSpace(publication.AssignmentId) || string.IsNullOrWhiteSpace(publication.ShiftId) ||
            string.IsNullOrWhiteSpace(publication.ProductionOrder) || string.IsNullOrWhiteSpace(publication.PartNumber) ||
            string.IsNullOrWhiteSpace(publication.Operation) ||
            publication.GoodQuantity < 0 || publication.RejectedQuantity < 0 ||
            (long)publication.GoodQuantity + publication.RejectedQuantity > int.MaxValue ||
            publication.IdealCycleSeconds <= 0)
            throw new InvalidOperationException("Invalid replacement candidate operands.");
    }
}
