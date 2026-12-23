namespace FactoryConnect.Abstractions;

/// <summary>Persistence for completed attempts produced by a trusted verifier.
/// Does not independently establish historical verification authority.</summary>
public interface IHistoricalVerificationAttemptStore
{
    Task RecordAsync(HistoricalVerificationAttempt attempt, CancellationToken cancellationToken = default);
    Task<HistoricalVerificationStatus> ReadStatusAsync(HistoricalVerificationIdentity identity,
        CancellationToken cancellationToken = default);
}
