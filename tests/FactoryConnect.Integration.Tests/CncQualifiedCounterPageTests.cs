using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class CncQualifiedCounterPageTests
{
    private static readonly Guid Machine = Guid.NewGuid();
    private static readonly CncQuantityCounterBinding Binding = new(Machine, "mtconnect:DEVICE", "mtconnect", "count", "part_count");

    [Fact]
    public async Task MixedSignalsAndEveryPageSplitPreserveCandidates()
    {
        DurableMachineObservation[] rows = [Row(1,"100"), Row(2,"ACTIVE","execution"), Row(3,"105"),
            Row(4,"105"), Row(5,"0"), Row(6,"3"), Row(7,"READY","execution")];
        var whole = await CncQualifiedCounterPage.EvaluateAsync(Binding, null, null, rows, 7, Accept);
        Assert.Equal(7, whole.ProcessedCount);
        Assert.Equal(new ulong[] {0,5,0,0,3}, whole.Candidates.Select(x => x.Delta.CandidateIncrement));
        for (var split = 0; split <= rows.Length; split++)
        {
            var first = await CncQualifiedCounterPage.EvaluateAsync(Binding, null, null, rows[..split], 7, Accept);
            var second = await CncQualifiedCounterPage.EvaluateAsync(Binding, first.AcceptedThrough, first.LastCounter, rows[split..], 7, Accept);
            Assert.Equal(whole.Candidates.ToArray(), first.Candidates.Concat(second.Candidates).ToArray());
            Assert.Equal(whole.AcceptedThrough, second.AcceptedThrough);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidOrUnqualifiedCounterHoldsFrontier(bool invalid)
    {
        var rows = new[] { Row(1,"100"), Row(2,"ACTIVE","execution"), Row(3,invalid ? null : "105"), Row(4,"110") };
        var result = await CncQualifiedCounterPage.EvaluateAsync(Binding, null, null, rows, 4,
            (_,_,_) => ValueTask.FromResult(invalid));
        Assert.Equal(new ObservationPosition(2), result.AcceptedThrough);
        Assert.Equal(2, result.ProcessedCount);
        Assert.Single(result.Candidates);
    }

    [Fact]
    public async Task MissingPositionIsRejected()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => CncQualifiedCounterPage.EvaluateAsync(
            Binding, null, null, [Row(1,"100"), Row(3,"105")], 2, Accept).AsTask());
    }

    private static ValueTask<bool> Accept(DurableMachineObservation previous, DurableMachineObservation current,
        CancellationToken token) => ValueTask.FromResult(true);

    private static DurableMachineObservation Row(ulong position, string? value, string address = "count")
    {
        var machine = new MachineId(Machine);
        return new(new ObservationPosition(position), new ObservationStreamId(machine, Binding.AcquisitionStreamKey), 1, position,
            new MachineObservation { MachineId=machine, Source="mtconnect", Address=address, Type=SignalType.Enumeration,
                Quality=ObservationQuality.Good, Value=value, Timestamp=DateTimeOffset.UnixEpoch.AddSeconds(position) });
    }
}
