using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class CncRetainedContinuityVerifierTests
{
    private static readonly MachineId Machine = new(Guid.NewGuid());
    private static readonly ObservationStreamId Stream = new(Machine, "mtconnect:DEVICE");

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    public async Task CompleteIntervalIncludesUnrelatedSignals(int batchSize)
    {
        var previous = Observation(1, 100);
        var current = Observation(5, 104);
        var reader = new Reader([Observation(2, 101, address: "execution"),
            Observation(3, 102, address: "temperature"), Observation(4, 103, address: "execution"), current]);
        Assert.True(await CncRetainedContinuityVerifier.VerifyAsync(reader, previous, current, batchSize, 4));
        Assert.All(reader.Requests, request => Assert.InRange(request.BatchSize, 1, batchSize));
        Assert.Equal(new ObservationPosition(1), reader.Requests[0].AfterPosition);
        Assert.Equal((4 + batchSize - 1) / batchSize, reader.Requests.Count);
    }

    [Fact]
    public async Task MissingPositionWrongSequenceAndIntermediateInstanceChangeAreRejected()
    {
        var previous = Observation(1, 100);
        var current = Observation(4, 103);
        foreach (var rows in new DurableMachineObservation[][]
        {
            [],
            [Observation(3, 102), current],
            [Observation(2, 102), Observation(3, 102), current],
            [Observation(2, 101, instance: 2), Observation(3, 102), current],
            [Observation(2, 101), Observation(3, 102)],
            [Observation(2, 101), Observation(3, 102), Observation(4, 103, address: "other")]
        })
            Assert.False(await CncRetainedContinuityVerifier.VerifyAsync(new Reader(rows), previous, current, 2, 3));
    }

    [Fact]
    public async Task UnexplainedSequenceGapAndExcessiveRangeAreRejectedWithoutReading()
    {
        var previous = Observation(1, 100);
        var reader = new Reader([]);
        Assert.False(await CncRetainedContinuityVerifier.VerifyAsync(reader, previous, Observation(2, 103), 2, 10));
        Assert.False(await CncRetainedContinuityVerifier.VerifyAsync(reader, previous, Observation(5, 104), 2, 3));
        Assert.False(await CncRetainedContinuityVerifier.VerifyAsync(reader, previous, Observation(2, 101, instance: 2), 2, 10));
        Assert.False(await CncRetainedContinuityVerifier.VerifyAsync(reader, previous, previous, 2, 10));
        Assert.Empty(reader.Requests);
    }

    [Fact]
    public async Task CancellationStopsVerificationBeforeReading()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var reader = new Reader([]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await CncRetainedContinuityVerifier.VerifyAsync(reader, Observation(1, 100),
                Observation(2, 101), 1, 1, cancellation.Token));
        Assert.Empty(reader.Requests);
    }

    private static DurableMachineObservation Observation(ulong position, ulong sequence,
        ulong instance = 1, string address = "count") =>
        new(new ObservationPosition(position), Stream, instance, sequence, new MachineObservation
        {
            MachineId = Machine, Source = "mtconnect", Address = address,
            Type = SignalType.Enumeration, Value = "100", Quality = ObservationQuality.Good,
            Timestamp = DateTimeOffset.UnixEpoch.AddSeconds((double)position)
        });

    private sealed class Reader(DurableMachineObservation[] rows) : IDurableObservationReader
    {
        public List<ObservationReadRequest> Requests { get; } = [];
        public ValueTask<ObservationReadBatch> ReadAsync(ObservationReadRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var remaining = rows.Where(row => row.Position > request.AfterPosition).ToArray();
            return ValueTask.FromResult(new ObservationReadBatch(request.StreamId,
                remaining.Take(request.BatchSize).ToArray(), remaining.Length > request.BatchSize));
        }
    }
}
