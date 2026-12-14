using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

// Read-only qualification. No quantity admission or checkpoint mutation.
public sealed class SqlServerCncContinuityQualifier(
    SqlServerCncPublicationDiscovery discovery,
    IAcquisitionEvidenceReader evidence,
    IDurableObservationReader observations)
{
    public async ValueTask<bool> VerifyAsync(DurableMachineObservation previous,
        DurableMachineObservation current, int maxPublications,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPublications);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxPublications, 4096);
        if (previous.StreamId != current.StreamId || previous.InstanceId != current.InstanceId ||
            previous.Position >= current.Position || previous.Sequence >= current.Sequence ||
            previous.Observation.Timestamp > current.Observation.Timestamp)
            return false;

        if (!await MatchesRetainedAsync(previous, cancellationToken) ||
            !await MatchesRetainedAsync(current, cancellationToken))
            return false;

        var identities = await discovery.FindAsync(previous.StreamId, previous.Position,
            current.Position, maxPublications, cancellationToken);
        return identities.Count switch
        {
            0 => false,
            1 => await CncAcquisitionCoverageVerifier.VerifyAsync(evidence, identities[0],
                previous, current, cancellationToken),
            _ => await CncCrossPublicationCoverageVerifier.VerifyAsync(evidence, identities,
                previous, current, maxPublications, cancellationToken)
        };
    }

    private async ValueTask<bool> MatchesRetainedAsync(DurableMachineObservation endpoint,
        CancellationToken cancellationToken)
    {
        var after = endpoint.Position.Value == 1 ? null : new ObservationPosition(endpoint.Position.Value - 1);
        var batch = await observations.ReadAsync(new ObservationReadRequest(endpoint.StreamId, after, 1),
            cancellationToken);
        if (batch.Observations.Count != 1)
            return false;
        var retained = batch.Observations[0];
        return retained.StreamId == endpoint.StreamId && retained.Position == endpoint.Position &&
            retained.InstanceId == endpoint.InstanceId && retained.Sequence == endpoint.Sequence &&
            SqlServerObservationEquivalence.AreEquivalent(retained.Observation, endpoint.Observation);
    }
}
