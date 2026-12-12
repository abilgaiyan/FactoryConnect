using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

// Explicit, bounded publication chain. The reader must verify each immutable
// publication against retained sources. No recovery or legacy-only response
// may bridge the interval.
public static class CncCrossPublicationCoverageVerifier
{
    public static async ValueTask<bool> VerifyAsync(
        IAcquisitionEvidenceReader reader, IReadOnlyList<string> identities,
        DurableMachineObservation previous, DurableMachineObservation current,
        int maxPublications, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPublications);
        if (identities.Count < 2 || identities.Count > maxPublications ||
            previous.StreamId != current.StreamId || previous.InstanceId != current.InstanceId ||
            previous.Position >= current.Position || previous.Sequence >= current.Sequence ||
            previous.Observation.Timestamp > current.Observation.Timestamp)
            return false;

        AcquisitionEvidenceRecord? prior = null;
        for (var index = 0; index < identities.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var identity = identities[index];
            if (string.IsNullOrWhiteSpace(identity))
                return false;
            var read = await reader.ReadExactAsync(previous.StreamId, identity, cancellationToken);
            if (read.Status != AcquisitionEvidenceReadStatus.Found || read.Record is not { } record ||
                !string.Equals(record.Identity, identity, StringComparison.Ordinal) ||
                record.Batch.AcquisitionEvidence is not { } response || !response.Recoveries.IsEmpty ||
                record.Batch.Checkpoint.StreamId != previous.StreamId ||
                record.Batch.Checkpoint.InstanceId != previous.InstanceId ||
                response.RequestedSequence < response.FirstSequence ||
                record.Batch.Checkpoint.NextSequence < response.RequestedSequence ||
                record.AcceptedThrough < record.AcceptedBefore)
                return false;

            if (prior is not null &&
                (prior.PublicationOrdinal == long.MaxValue ||
                 record.PublicationOrdinal != prior.PublicationOrdinal + 1 ||
                 !string.Equals(record.PreviousIdentity, prior.Identity, StringComparison.Ordinal) ||
                 record.AcceptedBefore != prior.AcceptedThrough ||
                 record.Batch.ExpectedCheckpoint != prior.Batch.Checkpoint ||
                 response.RequestedSequence != prior.Batch.Checkpoint.NextSequence))
                return false;

            if (index == 0 && !ContainsEndpoint(record, response, previous))
                return false;
            if (index == identities.Count - 1 && !ContainsEndpoint(record, response, current))
                return false;
            prior = record;
        }
        return true;
    }

    private static bool ContainsEndpoint(AcquisitionEvidenceRecord record,
        AcquisitionResponseEvidence response, DurableMachineObservation endpoint)
    {
        if (record.AcceptedThrough is null || endpoint.Position > record.AcceptedThrough ||
            endpoint.Position <= record.AcceptedBefore ||
            endpoint.Sequence < response.RequestedSequence || endpoint.Sequence > response.LastSequence ||
            endpoint.Sequence >= record.Batch.Checkpoint.NextSequence)
            return false;
        return record.Batch.Observations.Any(item => item.Sequence == endpoint.Sequence &&
            SqlServerObservationEquivalence.AreEquivalent(item.Observation, endpoint.Observation));
    }
}
