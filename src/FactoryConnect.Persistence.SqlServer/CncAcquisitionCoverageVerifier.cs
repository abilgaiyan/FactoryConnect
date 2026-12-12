using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

// The evidence reader verifies immutable publication content and retained sources.
// This first slice qualifies intervals contained in one response only.
public static class CncAcquisitionCoverageVerifier
{
    public static async ValueTask<bool> VerifyAsync(
        IAcquisitionEvidenceReader reader, string publicationIdentity,
        DurableMachineObservation previous, DurableMachineObservation current,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicationIdentity);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        if (previous.StreamId != current.StreamId || previous.InstanceId != current.InstanceId ||
            previous.Position >= current.Position || previous.Sequence >= current.Sequence ||
            previous.Observation.Timestamp > current.Observation.Timestamp)
            return false;

        var result = await reader.ReadExactAsync(previous.StreamId, publicationIdentity, cancellationToken);
        if (result.Status != AcquisitionEvidenceReadStatus.Found || result.Record is not { } record ||
            !string.Equals(record.Identity, publicationIdentity, StringComparison.Ordinal) ||
            record.Batch.AcquisitionEvidence is not { } response ||
            !response.Recoveries.IsEmpty ||
            record.Batch.Checkpoint.StreamId != previous.StreamId ||
            record.Batch.Checkpoint.InstanceId != previous.InstanceId ||
            record.AcceptedThrough is null || current.Position > record.AcceptedThrough ||
            previous.Position <= record.AcceptedBefore ||
            response.RequestedSequence < response.FirstSequence ||
            previous.Sequence < response.RequestedSequence ||
            current.Sequence > response.LastSequence ||
            current.Sequence >= record.Batch.Checkpoint.NextSequence)
            return false;

        var matchesPrevious = false;
        var matchesCurrent = false;
        foreach (var item in record.Batch.Observations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Sequence == previous.Sequence)
                matchesPrevious |= SqlServerObservationEquivalence.AreEquivalent(item.Observation, previous.Observation);
            if (item.Sequence == current.Sequence)
                matchesCurrent |= SqlServerObservationEquivalence.AreEquivalent(item.Observation, current.Observation);
        }
        return matchesPrevious && matchesCurrent;
    }
}
