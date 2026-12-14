using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class CncCounterDeltaEvaluatorTests
{
    private static readonly Guid Machine = Guid.NewGuid();
    private static readonly CncQuantityCounterBinding Binding =
        new(Machine, "mtconnect:DEVICE", "mtconnect", "count", "part_count");

    [Theory]
    [InlineData("100", "105", CncCounterDeltaDisposition.Increment, 5)]
    [InlineData("105", "105", CncCounterDeltaDisposition.Unchanged, 0)]
    [InlineData("105", "2", CncCounterDeltaDisposition.Reset, 0)]
    [InlineData(null, "110", CncCounterDeltaDisposition.Baseline, 0)]
    [InlineData("105", null, CncCounterDeltaDisposition.InvalidValue, 0)]
    [InlineData("105", "-1", CncCounterDeltaDisposition.InvalidValue, 0)]
    [InlineData("105", "1.5", CncCounterDeltaDisposition.InvalidValue, 0)]
    [InlineData("105", "18446744073709551616", CncCounterDeltaDisposition.InvalidValue, 0)]
    [InlineData("18446744073709551614", "18446744073709551615", CncCounterDeltaDisposition.Increment, 1)]
    public void EvaluatesCandidateDeltas(string? previous, string? current,
        CncCounterDeltaDisposition disposition, int increment)
    {
        var result = CncCounterDeltaEvaluator.Evaluate(Binding,
            Observation(1, previous), Observation(2, current), true);
        Assert.Equal(disposition, result.Disposition);
        Assert.Equal((ulong)increment, result.CandidateIncrement);
    }

    [Fact]
    public void FirstObservationNeverPublishesIncrement()
    {
        Assert.Equal(new CncCounterDeltaResult(CncCounterDeltaDisposition.Baseline, 0),
            CncCounterDeltaEvaluator.Evaluate(Binding, null, Observation(1, 100m), true));
    }

    [Fact]
    public void NumericValuesMustBeNonnegativeWholeCounters()
    {
        var prior = Observation(1, 100m);
        Assert.Equal(5UL, CncCounterDeltaEvaluator.Evaluate(Binding, prior, Observation(2, 105m), true).CandidateIncrement);
        foreach (var value in new object[] { -1m, 105.5m, decimal.MaxValue, true })
            Assert.Equal(CncCounterDeltaDisposition.InvalidValue,
                CncCounterDeltaEvaluator.Evaluate(Binding, prior, Observation(2, value), true).Disposition);
    }

    [Fact]
    public void ContinuityAndQualityFailuresNeverProduceIncrements()
    {
        var prior = Observation(1, "100");
        var current = Observation(2, "105");
        foreach (var result in new[]
        {
            CncCounterDeltaEvaluator.Evaluate(Binding, prior, current, false),
            CncCounterDeltaEvaluator.Evaluate(Binding, prior, Observation(2, "105", instance: 2), true),
            CncCounterDeltaEvaluator.Evaluate(Binding, prior, Observation(2, "105", sequence: 1), true),
            CncCounterDeltaEvaluator.Evaluate(Binding, prior, Observation(2, "105", timestampOffset: 0), true)
        })
            Assert.Equal(new CncCounterDeltaResult(CncCounterDeltaDisposition.ContinuityLost, 0), result);
        Assert.Equal(new CncCounterDeltaResult(CncCounterDeltaDisposition.InvalidValue, 0),
            CncCounterDeltaEvaluator.Evaluate(Binding, prior, Observation(2, "105", quality: ObservationQuality.Uncertain), true));
    }

    [Fact]
    public void ReplayAndForeignIdentityAreRejected()
    {
        var prior = Observation(1, "100");
        Assert.Throws<ArgumentException>(() => CncCounterDeltaEvaluator.Evaluate(Binding, prior, prior, true));
        Assert.Throws<ArgumentException>(() => CncCounterDeltaEvaluator.Evaluate(Binding, prior, Observation(2, "105", stream: "mtconnect:OTHER"), true));
        Assert.Throws<ArgumentException>(() => CncCounterDeltaEvaluator.Evaluate(Binding, prior, Observation(2, "105", address: "other"), true));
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
