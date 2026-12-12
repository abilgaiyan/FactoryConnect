using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

// Read-only identity proof. A missing retained row cannot be replaced by
// a later observation or by a matching value at another durable position.
public static class CncDurableObservationIdentityVerifier
{
    public static async ValueTask<bool> VerifyAsync(
        IDurableObservationReader reader, DurableMachineObservation expected,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();
        var position = expected.Position.Value;
        ObservationPosition? after = position == 1 ? null : new ObservationPosition(position - 1);
        var batch = await reader.ReadAsync(
            new ObservationReadRequest(expected.StreamId, after, 1), cancellationToken);
        if (batch.StreamId != expected.StreamId || batch.Observations.Count != 1)
            return false;
        var actual = batch.Observations[0];
        return actual.StreamId == expected.StreamId &&
            actual.Position == expected.Position &&
            actual.InstanceId == expected.InstanceId &&
            actual.Sequence == expected.Sequence &&
            SqlServerObservationEquivalence.AreEquivalent(actual.Observation, expected.Observation);
    }
}
