using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class CncAcquisitionCoverageVerifierTests
{
    private static readonly MachineId Machine = new(Guid.NewGuid());
    private static readonly ObservationStreamId Stream = new(Machine, "mtconnect:DEVICE");
    private static readonly Guid Publication = Guid.NewGuid();
    private static readonly string Identity = AcquisitionPublicationIdentity.Create(Stream, Publication);

    [Fact]
    public async Task VerifiedFilteredResponseQualifiesNonconsecutiveSequences()
    {
        var previous = Observation(10, 100, "500");
        var current = Observation(11, 104, "505");
        Assert.True(await Verify(new(AcquisitionEvidenceReadStatus.Found, Record(previous, current)), previous, current));
    }

    [Theory]
    [InlineData(AcquisitionEvidenceReadStatus.Absent)]
    [InlineData(AcquisitionEvidenceReadStatus.Corrupt)]
    [InlineData(AcquisitionEvidenceReadStatus.UnsupportedEncoding)]
    [InlineData(AcquisitionEvidenceReadStatus.Found)]
    public async Task MissingOrUnqualifiedPublicationIsRejected(AcquisitionEvidenceReadStatus status)
    {
        Assert.False(await Verify(new(status), Observation(10, 100, "500"), Observation(11, 104, "505")));
    }

    [Fact]
    public async Task PublicationBoundariesAndRecoveryAreEnforced()
    {
        var previous = Observation(10, 100, "500");
        var current = Observation(11, 104, "505");
        var record = Record(previous, current);
        var response = record.Batch.AcquisitionEvidence!;
        var recovery = new AcquisitionRecoveryEvidence(AcquisitionRecoveryReason.OutOfRange,
            1, 1, 90, 100, "test", "v1");
        foreach (var invalid in new AcquisitionEvidenceRecord[]
        {
            record with { Identity = "other" },
            record with { AcceptedBefore = previous.Position },
            record with { AcceptedThrough = previous.Position },
            record with { AcceptedThrough = null },
            record with { Batch = Batch(previous, current, null) },
            record with { Batch = Batch(previous, current, response with { Recoveries = [recovery] }) },
            record with { Batch = Batch(previous, current, response with { FirstSequence = 101 }) },
            record with { Batch = Batch(previous, current, response with { RequestedSequence = 101 }) },
            record with { Batch = Batch(previous, current, response with { LastSequence = 103 }) },
            record with { Batch = Batch(previous, current, response, nextSequence: 104) },
            record with { Batch = Batch(previous, current, response, instance: 2) }
        })
            Assert.False(await Verify(new(AcquisitionEvidenceReadStatus.Found, invalid), previous, current));
    }

    [Fact]
    public async Task ExactCounterContentAndEndpointIdentityAreRequired()
    {
        var previous = Observation(10, 100, "500");
        var current = Observation(11, 104, "505");
        var result = new AcquisitionEvidenceReadResult(AcquisitionEvidenceReadStatus.Found, Record(previous, current));
        Assert.False(await Verify(result, previous, Observation(11, 104, "506")));
        Assert.False(await Verify(result, Observation(10, 100, "499"), current));
        Assert.False(await Verify(result, previous, Observation(11, 104, "505", instance: 2)));
        Assert.False(await Verify(result, current, previous));
        Assert.False(await Verify(result, previous, previous));
    }

    private static ValueTask<bool> Verify(AcquisitionEvidenceReadResult result,
        DurableMachineObservation previous, DurableMachineObservation current) =>
        CncAcquisitionCoverageVerifier.VerifyAsync(new Reader(result), Identity, previous, current);

    private static AcquisitionEvidenceRecord Record(DurableMachineObservation previous, DurableMachineObservation current) =>
        new(Identity, 1, null, new ObservationIngestionBatch(new ObservationCheckpoint(Stream, 1, 100),
            new ObservationCheckpoint(Stream, 1, 105),
            [new(previous.Sequence, previous.Observation), new(current.Sequence, current.Observation)],
            DateTimeOffset.UnixEpoch.AddSeconds(200), new AcquisitionResponseEvidence(Publication, 100, 90, 110, [])),
            new ObservationPosition(9), current.Position, [],
            new AcquisitionOpeningBoundary(AcquisitionOpeningBoundaryKind.UnverifiedLegacyPrefix,
                new ObservationPosition(9), new ObservationCheckpoint(Stream, 1, 100)));

    private static ObservationIngestionBatch Batch(DurableMachineObservation previous, DurableMachineObservation current,
        AcquisitionResponseEvidence? response, ulong nextSequence = 105, ulong instance = 1) =>
        new(new ObservationCheckpoint(Stream, 1, 100), new ObservationCheckpoint(Stream, instance, nextSequence),
            [new(previous.Sequence, previous.Observation), new(current.Sequence, current.Observation)],
            DateTimeOffset.UnixEpoch.AddSeconds(200), response);

    private static DurableMachineObservation Observation(ulong position, ulong sequence, string value, ulong instance = 1) =>
        new(new ObservationPosition(position), Stream, instance, sequence, new MachineObservation
        {
            MachineId = Machine, Source = "mtconnect", Address = "count", Type = SignalType.Enumeration,
            Value = value, Quality = ObservationQuality.Good,
            Timestamp = DateTimeOffset.UnixEpoch.AddSeconds((double)position)
        });

    private sealed class Reader(AcquisitionEvidenceReadResult result) : IAcquisitionEvidenceReader
    {
        public ValueTask<AcquisitionEvidenceReadResult> ReadExactAsync(ObservationStreamId stream, string identity,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(result);

        public ValueTask<AcquisitionRecoveryReadResult> ReadRecoveryExactAsync(ObservationStreamId stream,
            string publicationIdentity, string recoveryIdentity, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Recovery evidence is not independently qualified by this verifier.");
    }
}
