namespace FactoryConnect.Abstractions;

public enum HistoricalVerificationOutcome
{
    Verified = 1,
    IntegrityDiscrepancy,
    MissingHistoricalAuthority,
    UnsupportedCodec,
    OperationalFailure,
    Cancelled
}

public enum HistoricalVerificationStatus { Pending, Verified, Invalid }

/// <summary>A completed attempt record; constructing it does not confer verification authority.</summary>
public sealed record HistoricalVerificationAttempt
{
    public HistoricalVerificationAttempt(Guid attemptId, HistoricalVerificationIdentity identity,
        DateTimeOffset startedAt, DateTimeOffset completedAt, HistoricalVerificationOutcome outcome)
    {
        if (attemptId == Guid.Empty) throw new ArgumentException("Attempt identity is required.", nameof(attemptId));
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentOutOfRangeException.ThrowIfLessThan(completedAt, startedAt);
        if (!Enum.IsDefined(outcome)) throw new ArgumentOutOfRangeException(nameof(outcome));
        AttemptId = attemptId;
        Identity = identity;
        StartedAt = startedAt.ToUniversalTime();
        CompletedAt = completedAt.ToUniversalTime();
        Outcome = outcome;
    }

    public Guid AttemptId { get; }
    public HistoricalVerificationIdentity Identity { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset CompletedAt { get; }
    public HistoricalVerificationOutcome Outcome { get; }

    /// <summary>Conservative reduction of trusted, applicable attempt records.
    /// Discrepancies remain sticky until a separately authorized resolution contract exists.
    /// This does not establish current publication membership or freshness.</summary>
    public static HistoricalVerificationStatus ResolveStatus(HistoricalVerificationIdentity identity,
        IEnumerable<HistoricalVerificationAttempt> attempts)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(attempts);
        var status = HistoricalVerificationStatus.Pending;
        foreach (var attempt in attempts)
        {
            if (attempt.Identity != identity) continue;
            if (attempt.Outcome == HistoricalVerificationOutcome.IntegrityDiscrepancy)
                return HistoricalVerificationStatus.Invalid;
            if (attempt.Outcome == HistoricalVerificationOutcome.Verified)
                status = HistoricalVerificationStatus.Verified;
        }
        return status;
    }
}
