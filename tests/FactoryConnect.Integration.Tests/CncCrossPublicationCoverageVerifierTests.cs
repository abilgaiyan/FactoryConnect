using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class CncCrossPublicationCoverageVerifierTests
{
    private static readonly MachineId Machine = new(Guid.NewGuid());
    private static readonly ObservationStreamId Stream = new(Machine, "mtconnect:DEVICE");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContinuousChainQualifiesWithOrWithoutEmptyIntermediateResponse(bool empty)
    {
        var (previous, current, records) = Chain(empty);
        Assert.True(await Verify(records, previous, current));
    }

    [Theory]
    [InlineData("ordinal")]
    [InlineData("identity")]
    [InlineData("position")]
    [InlineData("cursor")]
    [InlineData("recovery")]
    [InlineData("legacy")]
    [InlineData("instance")]
    [InlineData("buffer")]
    public async Task BrokenIntermediatePublicationIsRejected(string fault)
    {
        var (previous, current, records) = Chain(true);
        var middle = records[1];
        var batch = middle.Batch;
        var response = batch.AcquisitionEvidence!;
        records[1] = fault switch
        {
            "ordinal" => middle with { PublicationOrdinal = 9 },
            "identity" => middle with { PreviousIdentity = "foreign" },
            "position" => middle with { AcceptedBefore = null },
            "cursor" => middle with { Batch = Replace(batch, response with { RequestedSequence = 106 }) },
            "recovery" => middle with { Batch = Replace(batch, response with
            {
                Recoveries = [new(AcquisitionRecoveryReason.OutOfRange, 1, 1, 105, 106, "test", "v1")]
            }) },
            "legacy" => middle with { Batch = Replace(batch, null) },
            "instance" => middle with { Batch = Replace(batch, response, 2) },
            "buffer" => middle with { Batch = Replace(batch, response with { FirstSequence = 106 }) },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        Assert.False(await Verify(records, previous, current));
    }

    [Fact]
    public async Task MissingPublicationAndBoundedChainAreRejected()
    {
        var (previous, current, records) = Chain(true);
        var reader = new Reader([records[0], records[2]]);
        var identities = records.Select(record => record.Identity).ToArray();
        Assert.False(await CncCrossPublicationCoverageVerifier.VerifyAsync(reader, identities, previous, current, 3));
        Assert.False(await Verify([records[0], records[2]], previous, current));
        Assert.False(await CncCrossPublicationCoverageVerifier.VerifyAsync(new Reader(records), identities, previous, current, 2));
        Assert.False(await Verify(records, previous, Observation(current.Position.Value, current.Sequence, "999")));
    }

    private static ValueTask<bool> Verify(AcquisitionEvidenceRecord[] records,
        DurableMachineObservation previous, DurableMachineObservation current) =>
        CncCrossPublicationCoverageVerifier.VerifyAsync(new Reader(records),
            records.Select(record => record.Identity).ToArray(), previous, current, 3);

    private static (DurableMachineObservation Previous, DurableMachineObservation Current, AcquisitionEvidenceRecord[] Records) Chain(bool empty)
    {
        var previous = Observation(10, 100, "500");
        var current = Observation(empty ? 11UL : 12UL, 108, "510");
        var intermediate = Observation(11, 106, "READY");
        var a = Record(1, null, new ObservationPosition(9), previous.Position, 100, 105,
            [new(previous.Sequence, previous.Observation)]);
        var b = Record(2, a.Identity, previous.Position, empty ? previous.Position : intermediate.Position, 105, 108,
            empty ? [] : [new(intermediate.Sequence, intermediate.Observation)]);
        var c = Record(3, b.Identity, b.AcceptedThrough, current.Position, 108, 112,
            [new(current.Sequence, current.Observation)]);
        return (previous, current, [a, b, c]);
    }

    private static AcquisitionEvidenceRecord Record(long ordinal, string? prior, ObservationPosition? before,
        ObservationPosition? through, ulong requested, ulong next, SequencedMachineObservation[] observations)
    {
        var publication = Guid.NewGuid();
        return new(AcquisitionPublicationIdentity.Create(Stream, publication), ordinal, prior,
            new ObservationIngestionBatch(new ObservationCheckpoint(Stream, 1, requested),
                new ObservationCheckpoint(Stream, 1, next), observations, DateTimeOffset.UnixEpoch,
                new AcquisitionResponseEvidence(publication, requested, 90, 120, [])),
            before, through, [], new AcquisitionOpeningBoundary(AcquisitionOpeningBoundaryKind.UnverifiedLegacyPrefix,
                new ObservationPosition(9), new ObservationCheckpoint(Stream, 1, 100)));
    }

    private static ObservationIngestionBatch Replace(ObservationIngestionBatch batch, AcquisitionResponseEvidence? response,
        ulong instance = 1) => new(batch.ExpectedCheckpoint, new ObservationCheckpoint(Stream, instance, batch.Checkpoint.NextSequence),
            batch.Observations, batch.SuccessfulContactTime, response);

    private static DurableMachineObservation Observation(ulong position, ulong sequence, string value) =>
        new(new ObservationPosition(position), Stream, 1, sequence, new MachineObservation
        {
            MachineId = Machine, Source = "mtconnect", Address = value == "READY" ? "execution" : "count",
            Type = SignalType.Enumeration, Value = value, Quality = ObservationQuality.Good,
            Timestamp = DateTimeOffset.UnixEpoch.AddSeconds((double)position)
        });

    private sealed class Reader(AcquisitionEvidenceRecord[] records) : IAcquisitionEvidenceReader
    {
        public ValueTask<AcquisitionEvidenceReadResult> ReadExactAsync(ObservationStreamId stream, string identity,
            CancellationToken cancellationToken = default)
        {
            var record = records.SingleOrDefault(item => item.Identity == identity);
            return ValueTask.FromResult(record is null
                ? new AcquisitionEvidenceReadResult(AcquisitionEvidenceReadStatus.Absent)
                : new AcquisitionEvidenceReadResult(AcquisitionEvidenceReadStatus.Found, record));
        }

        public ValueTask<AcquisitionRecoveryReadResult> ReadRecoveryExactAsync(ObservationStreamId stream,
            string publicationIdentity, string recoveryIdentity, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Recovery cannot qualify continuity.");
    }
}
