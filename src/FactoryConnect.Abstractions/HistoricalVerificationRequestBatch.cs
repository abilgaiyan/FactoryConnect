namespace FactoryConnect.Abstractions;

public enum HistoricalVerificationRequestMode
{
    PendingOnly = 1,
    Reverify = 2
}

/// <summary>
/// One resolved execution batch within an administrator request. A request spanning
/// machines or source cuts requires separate batches under the same request ID.
/// The caller supplies an authenticated actor and archive-resolved identities.
/// Construction does not authorize work or establish publication membership.
/// </summary>
public sealed class HistoricalVerificationRequestBatch
{
    public HistoricalVerificationRequestBatch(Guid requestId, Guid requestedByUserId,
        DateTimeOffset requestedAt, HistoricalVerificationRequestMode mode,
        IReadOnlyList<HistoricalVerificationIdentity> identities)
    {
        if (requestId == Guid.Empty) throw new ArgumentException("Request ID is required.", nameof(requestId));
        if (requestedByUserId == Guid.Empty) throw new ArgumentException("Actor ID is required.", nameof(requestedByUserId));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        RequestId = requestId;
        RequestedByUserId = requestedByUserId;
        RequestedAtUtc = requestedAt.ToUniversalTime();
        Mode = mode;
        Identities = HistoricalVerificationBatch.Snapshot(identities);
    }

    public Guid RequestId { get; }
    public Guid RequestedByUserId { get; }
    public DateTimeOffset RequestedAtUtc { get; }
    public HistoricalVerificationRequestMode Mode { get; }
    public IReadOnlyList<HistoricalVerificationIdentity> Identities { get; }
}

/// <summary>Shared shape validation for administrator and automatic execution.</summary>
public static class HistoricalVerificationBatch
{
    public const string VerificationContract = "historical/archive-result/1";
    public const int MaximumCount = 128;

    public static IReadOnlyList<HistoricalVerificationIdentity> Snapshot(
        IReadOnlyList<HistoricalVerificationIdentity> identities)
    {
        ArgumentNullException.ThrowIfNull(identities);
        var count = identities.Count;
        if (count is < 1 or > MaximumCount)
            throw new ArgumentOutOfRangeException(nameof(identities));

        var work = new HistoricalVerificationIdentity[count];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var identity = identities[i];
            ArgumentNullException.ThrowIfNull(identity);
            work[i] = identity;
            if (identity.ProcessorId != work[0].ProcessorId || identity.SourceCut != work[0].SourceCut ||
                identity.VerificationContract != VerificationContract || !ids.Add(identity.Publication.ResultId!))
                throw new ArgumentException("Batch requires distinct results at one exact cut and contract.", nameof(identities));
        }
        return Array.AsReadOnly(work);
    }
}
