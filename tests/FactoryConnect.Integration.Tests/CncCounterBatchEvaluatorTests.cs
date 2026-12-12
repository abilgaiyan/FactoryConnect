using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class CncCounterBatchEvaluatorTests
{
    private static readonly Guid Machine = Guid.NewGuid();
    private static readonly CncQuantityCounterBinding Binding =
        new(Machine, "mtconnect:DEVICE", "mtconnect", "count", "part_count");

    [Fact]
    public void EveryBatchSplitPreservesCandidateSequenceAndBaseline()
    {
        DurableMachineObservation[] observations =
        [
            Observation(1, "100"), Observation(2, "105"), Observation(3, "105"),
            Observation(4, "0"), Observation(5, "3"), Observation(6, null),
            Observation(7, "20"), Observation(8, "25"),
            Observation(9, "100", instance: 2), Observation(10, "102", instance: 2)
        ];
        static bool Coverage(DurableMachineObservation previous, DurableMachineObservation current) =>
            previous.InstanceId == current.InstanceId && current.Position != new ObservationPosition(8);
        var whole = CncCounterBatchEvaluator.Evaluate(Binding, null, observations, Coverage);
        Assert.Equal(new ulong[] { 0, 5, 0, 0, 3, 0, 0, 0, 0, 2 },
            whole.Candidates.Select(candidate => candidate.Delta.CandidateIncrement).ToArray());
        for (var split = 0; split <= observations.Length; split++)
        {
            var first = CncCounterBatchEvaluator.Evaluate(Binding, null, observations[..split], Coverage);
            var second = CncCounterBatchEvaluator.Evaluate(Binding, first.LastCounterObservation, observations[split..], Coverage);
            Assert.Equal(whole.Candidates.ToArray(), first.Candidates.Concat(second.Candidates).ToArray());
            Assert.Same(whole.LastCounterObservation, second.LastCounterObservation);
        }
    }

    [Fact]
    public void EmptyBatchPreservesBaselineAndDoesNotConsultCoverage()
    {
        var baseline = Observation(1, "100");
        var result = CncCounterBatchEvaluator.Evaluate(Binding, baseline, [],
            (_, _) => throw new InvalidOperationException("No pair exists."));
        Assert.Same(baseline, result.LastCounterObservation);
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public void ReplayAndForeignIdentityAreRejectedBeforeCoverage()
    {
        var baseline = Observation(2, "100");
        static bool UnexpectedCoverage(DurableMachineObservation previous, DurableMachineObservation current) =>
            throw new InvalidOperationException("Invalid pair must not reach coverage.");
        Assert.Throws<ArgumentException>(() => CncCounterBatchEvaluator.Evaluate(Binding, baseline, [baseline], UnexpectedCoverage));
        Assert.Throws<ArgumentException>(() => CncCounterBatchEvaluator.Evaluate(Binding, baseline, [Observation(1, "99")], UnexpectedCoverage));
        Assert.Throws<ArgumentException>(() => CncCounterBatchEvaluator.Evaluate(Binding, baseline,
            [Observation(3, "105", address: "other")], UnexpectedCoverage));
        Assert.Throws<ArgumentException>(() => CncCounterBatchEvaluator.Evaluate(Binding,
            Observation(1, "100", stream: "mtconnect:OTHER"), [], UnexpectedCoverage));
    }

    private static DurableMachineObservation Observation(ulong position, object? value,
        ulong instance = 1, ulong? sequence = null, int? timestampOffset = null,
        ObservationQuality quality = ObservationQuality.Good,
        string stream = "mtconnect:DEVICE", string address = "count")
    {
        var machine = new MachineId(Machine);
        return new DurableMachineObservation(new ObservationPosition(position),
            new ObservationStreamId(machine, stream), instance, sequence ?? position,
            new MachineObservation
            {
                MachineId = machine, Source = "mtconnect", Address = address,
                Type = value is decimal ? SignalType.Numeric : SignalType.Enumeration,
                Value = value, Quality = quality,
                Timestamp = DateTimeOffset.UnixEpoch.AddSeconds(timestampOffset ?? (int)position)
            });
    }
}
