using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class CncCounterCheckpointRecoveryTests
{
    private static readonly Guid Machine = Guid.NewGuid();
    private static readonly ObservationStreamId Stream = new(new MachineId(Machine), "mtconnect:DEVICE");
    private static readonly ObservationProcessorId Processor = new("cnc-counter-test");
    private static readonly CncQuantityCounterBinding Binding =
        new(Machine, "mtconnect:DEVICE", "mtconnect", "count", "part_count");

    [Theory]
    [InlineData(1)]
    [InlineData(500)]
    public async Task RestoresExactCommittedObservationAndContinuesBatch(int position)
    {
        var ct = CancellationToken.None;
        var baseline = Observation((ulong)position, "100");
        var next = Observation((ulong)position + 1, "105");
        var store = new Checkpoints(new(Processor, Stream, baseline.Position));
        var reader = new Reader(new(Stream, [baseline], true));
        var restored = await CncCounterCheckpointRecovery.ReadAsync(Binding, Processor, store, reader, ct);
        Assert.Same(baseline, restored);
        var request = Assert.IsType<ObservationReadRequest>(reader.Request);
        Assert.Equal(Stream, request.StreamId);
        Assert.Equal(1, request.BatchSize);
        Assert.Equal(position == 1 ? null : new ObservationPosition((ulong)position - 1), request.AfterPosition);
        var result = CncCounterBatchEvaluator.Evaluate(Binding, restored, [next], (_, _) => true);
        Assert.Equal(5UL, Assert.Single(result.Candidates).Delta.CandidateIncrement);
    }

    [Fact]
    public async Task MissingCheckpointDoesNotReadObservations()
    {
        var reader = new Reader(new(Stream, [], false));
        Assert.Null(await CncCounterCheckpointRecovery.ReadAsync(Binding, Processor, new Checkpoints(null), reader));
        Assert.Null(reader.Request);
    }

    [Fact]
    public async Task MissingOrSubstitutedEvidenceFailsClosed()
    {
        var store = new Checkpoints(new(Processor, Stream, new ObservationPosition(5)));
        foreach (var batch in new ObservationReadBatch[]
        {
            new(Stream, [], false),
            new(Stream, [Observation(6, "105")], false),
            new(Stream, [Observation(4, "99")], false)
        })
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await CncCounterCheckpointRecovery.ReadAsync(Binding, Processor, store, new Reader(batch)));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await CncCounterCheckpointRecovery.ReadAsync(Binding, Processor, store,
                new Reader(new(Stream, [Observation(5, "100", "other")], false))));
    }

    [Fact]
    public async Task ForeignCheckpointIsRejectedBeforeReadingEvidence()
    {
        var reader = new Reader(new(Stream, [], false));
        var foreign = new ObservationStreamId(new MachineId(Machine), "mtconnect:OTHER");
        foreach (var checkpoint in new ObservationProcessingCheckpoint[]
        {
            new(new ObservationProcessorId("other"), Stream, new ObservationPosition(5)),
            new(Processor, foreign, new ObservationPosition(5))
        })
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await CncCounterCheckpointRecovery.ReadAsync(Binding, Processor, new Checkpoints(checkpoint), reader));
        Assert.Null(reader.Request);
    }

    [Fact]
    public async Task InvalidCommittedValueIsRetainedWithoutBridging()
    {
        var baseline = Observation(5, null);
        var restored = await CncCounterCheckpointRecovery.ReadAsync(Binding, Processor,
            new Checkpoints(new(Processor, Stream, baseline.Position)),
            new Reader(new(Stream, [baseline], false)));
        Assert.Same(baseline, restored);
        var result = CncCounterBatchEvaluator.Evaluate(Binding, restored, [Observation(6, "105")], (_, _) => true);
        Assert.Equal(new CncCounterDeltaResult(CncCounterDeltaDisposition.Baseline, 0), Assert.Single(result.Candidates).Delta);
    }

    private static DurableMachineObservation Observation(ulong position, string? value, string address = "count") =>
        new(new ObservationPosition(position), Stream, 1, position, new MachineObservation
        {
            MachineId = new MachineId(Machine), Source = "mtconnect", Address = address,
            Type = SignalType.Enumeration, Value = value, Quality = ObservationQuality.Good,
            Timestamp = DateTimeOffset.UnixEpoch.AddSeconds((double)position)
        });

    private sealed class Checkpoints(ObservationProcessingCheckpoint? checkpoint) : IObservationProcessingCheckpointStore
    {
        public ValueTask<ObservationProcessingCheckpoint?> ReadCheckpointAsync(ObservationProcessorId processorId,
            ObservationStreamId streamId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(checkpoint);

        public ValueTask CommitAsync(ObservationProcessingCommit commit, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Recovery must not commit.");
    }

    private sealed class Reader(ObservationReadBatch batch) : IDurableObservationReader
    {
        public ObservationReadRequest? Request { get; private set; }
        public ValueTask<ObservationReadBatch> ReadAsync(ObservationReadRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return ValueTask.FromResult(batch);
        }
    }
}
