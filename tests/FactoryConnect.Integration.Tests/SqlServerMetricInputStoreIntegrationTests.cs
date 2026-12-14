using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Xunit;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerMetricInputStoreIntegrationTests :
    IClassFixture<SqlServerTestDatabaseFixture>
{
    private readonly SqlServerTestDatabaseFixture _fixture;

    public SqlServerMetricInputStoreIntegrationTests(
        SqlServerTestDatabaseFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AppendAllocatesOrderedPositionsAndIdenticalReplayPreservesPosition()
    {
        var machineId = NewMachineId();
        var store = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var first = CreateAppend(machineId, "fact-1", 10m, minute: 0);
        var second = CreateAppend(machineId, "fact-2", 20m, minute: 1);

        var positionedFirst = await store.AppendAsync(first, CancellationToken.None);
        var replayedFirst = await store.AppendAsync(first, CancellationToken.None);
        var positionedSecond = await store.AppendAsync(second, CancellationToken.None);

        Assert.Equal(1UL, positionedFirst.Position.Value);
        Assert.Equal(positionedFirst, replayedFirst);
        Assert.Equal(2UL, positionedSecond.Position.Value);
    }

    [Fact]
    public async Task ConflictingReplayIsRejectedWithoutAllocatingAnotherPosition()
    {
        var machineId = NewMachineId();
        var store = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var original = CreateAppend(machineId, "fact-conflict", 10m, minute: 10);
        var conflicting = CreateAppend(machineId, "fact-conflict", 11m, minute: 10);

        await store.AppendAsync(original, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.AppendAsync(conflicting, CancellationToken.None));

        var next = await store.AppendAsync(
            CreateAppend(machineId, "fact-after-conflict", 12m, minute: 11),
            CancellationToken.None);

        Assert.Equal(2UL, next.Position.Value);
    }

    [Fact]
    public async Task OrderedReaderHonorsAfterPositionAndMaximumCount()
    {
        var machineId = NewMachineId();
        var store = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var streamId = MetricInputStreamId.ForMachine(machineId);

        for (var index = 0; index < 4; index++)
        {
            await store.AppendAsync(
                CreateAppend(
                    machineId,
                    $"fact-read-{index}",
                    index + 1m,
                    minute: 20 + index),
                CancellationToken.None);
        }

        var firstBatch = await store.ReadAsync(
            new MetricInputReadRequest(
                streamId,
                afterPosition: null,
                maxCount: 2),
            CancellationToken.None);

        Assert.Equal(2, firstBatch.Facts.Count);
        Assert.Equal(1UL, firstBatch.Facts[0].Position.Value);
        Assert.Equal(2UL, firstBatch.Facts[1].Position.Value);
        Assert.Equal(2UL, firstBatch.ThroughPosition!.Value);

        var secondBatch = await store.ReadAsync(
            new MetricInputReadRequest(
                streamId,
                firstBatch.ThroughPosition,
                maxCount: 2),
            CancellationToken.None);

        Assert.Equal(2, secondBatch.Facts.Count);
        Assert.Equal(3UL, secondBatch.Facts[0].Position.Value);
        Assert.Equal(4UL, secondBatch.Facts[1].Position.Value);
        Assert.Equal(4UL, secondBatch.ThroughPosition!.Value);
    }

    [Fact]
    public async Task MachineScopedStreamsAllocateProgressIndependently()
    {
        var machineOneId = NewMachineId();
        var machineTwoId = NewMachineId();
        var store = new SqlServerMetricInputStore(_fixture.ConnectionString);

        var machineOne = await store.AppendAsync(
            CreateAppend(machineOneId, "fact-machine-1", 1m, minute: 30),
            CancellationToken.None);
        var machineTwo = await store.AppendAsync(
            CreateAppend(machineTwoId, "fact-machine-2", 1m, minute: 30),
            CancellationToken.None);

        Assert.Equal(1UL, machineOne.Position.Value);
        Assert.Equal(1UL, machineTwo.Position.Value);
        Assert.NotEqual(machineOne.StreamId, machineTwo.StreamId);
    }

    [Fact]
    public async Task ConcurrentDifferentFactsReceiveDistinctConsecutivePositions()
    {
        var machineId = NewMachineId();
        var store = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var first = CreateAppend(machineId, "fact-concurrent-1", 1m, minute: 40);
        var second = CreateAppend(machineId, "fact-concurrent-2", 2m, minute: 41);

        var results = await Task.WhenAll(
            store.AppendAsync(first, CancellationToken.None).AsTask(),
            store.AppendAsync(second, CancellationToken.None).AsTask());

        var positions = results
            .Select(static result => result.Position.Value)
            .OrderBy(static position => position)
            .ToArray();

        Assert.Collection(
            positions,
            static position => Assert.Equal(1UL, position),
            static position => Assert.Equal(2UL, position));

        var batch = await store.ReadAsync(
            new MetricInputReadRequest(
                MetricInputStreamId.ForMachine(machineId),
                afterPosition: null,
                maxCount: 10),
            CancellationToken.None);

        Assert.Equal(2, batch.Facts.Count);
        Assert.Equal(2, batch.Facts.Select(static fact => fact.Fact.Id).Distinct().Count());
    }

    [Fact]
    public async Task ConcurrentIdenticalReplayProducesOneFactAndOneStablePosition()
    {
        var machineId = NewMachineId();
        var store = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var append = CreateAppend(machineId, "fact-concurrent-replay", 3m, minute: 50);

        var results = await Task.WhenAll(
            store.AppendAsync(append, CancellationToken.None).AsTask(),
            store.AppendAsync(append, CancellationToken.None).AsTask());

        Assert.Equal(results[0], results[1]);
        Assert.Equal(1UL, results[0].Position.Value);

        var batch = await store.ReadAsync(
            new MetricInputReadRequest(
                MetricInputStreamId.ForMachine(machineId),
                afterPosition: null,
                maxCount: 10),
            CancellationToken.None);

        var persisted = Assert.Single(batch.Facts);
        Assert.Equal(results[0], persisted);
    }

    [Fact]
    public async Task SeparateMachineStreamsAllocateIndependentlyUnderConcurrency()
    {
        var firstMachineId = NewMachineId();
        var secondMachineId = NewMachineId();
        var store = new SqlServerMetricInputStore(_fixture.ConnectionString);

        var results = await Task.WhenAll(
            store.AppendAsync(
                CreateAppend(firstMachineId, "fact-concurrent-machine-1", 1m, minute: 55),
                CancellationToken.None).AsTask(),
            store.AppendAsync(
                CreateAppend(secondMachineId, "fact-concurrent-machine-2", 1m, minute: 55),
                CancellationToken.None).AsTask());

        Assert.All(results, static result => Assert.Equal(1UL, result.Position.Value));
        Assert.NotEqual(results[0].StreamId, results[1].StreamId);
    }

    [Fact]
    public async Task SupervisorQuantityReplayPreservesSixPositionsAndExactOperands()
    {
        var machine = NewMachineId();
        var store = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var operands = new[]
        {
            ("quantity.good", 118m), ("quantity.part-count-increment", 120m),
            ("quantity.rejected", 2m), ("quantity.good", 120m),
            ("quantity.part-count-increment", 123m), ("quantity.rejected", 3m),
        };
        var inputs = operands.Select((operand, index) =>
        {
            var original = CreateAppend(machine, $"supervisor-fact-{index}", operand.Item2, index);
            var firstShift = index < 3;
            var starts = new DateTimeOffset(2026, 10, 28, firstShift ? 2 : 10, firstShift ? 0 : 30, 0, TimeSpan.Zero);
            var ends = starts.AddMinutes(firstShift ? 510 : 480);
            var shift = new ShiftId(firstShift ? "SHIFT-1" : "SHIFT-2");
            var schedule = new ShiftScheduleAssignmentId(firstShift
                ? "DEWAS-SR-GG003-0730-SHIFT-1" : "DEWAS-SR-GG003-0730-SHIFT-2");
            return new DurableMetricInputAppend(
                original.StreamId,
                original.Fact with
                {
                    ShiftId = shift,
                    ShiftScheduleAssignmentId = schedule,
                    StartsAtUtc = ends.AddTicks(-1),
                    EndsAtUtc = ends.AddTicks(-1),
                    Key = operand.Item1,
                    Unit = "count",
                    SourceQuantityEvidenceId = new ProductionQuantityEvidenceId(
                        index < 3 ? "supervisor-publication:dba33da8-72ec-4e7a-b42f-0b82c3006f8d"
                            : "supervisor-publication:a0a7c191-526f-4ead-a8bc-4079ae5a39ef"),
                },
                new ShiftOccurrenceId(original.Fact.SiteId, schedule, shift, starts, ends),
                new ProductionDayId(original.Fact.SiteId, new DateOnly(2026, 10, 28)));
        }).ToArray();
        var stream = new ObservationStreamId(machine, "supervisor-production-quantity");
        var previous = new ObservationProcessorId("legacy-quantity");
        var selected = new ObservationProcessorId("supervisor-production-quantity");
        var processing = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);
        ProductionContextProcessingCommit Commit(ObservationProcessorId processor,
            DurableMetricInputAppend[] batch) => new()
        {
            ExpectedCheckpoint = null,
            NextCheckpoint = new ObservationProcessingCheckpoint(processor, stream, new ObservationPosition(2)),
            MetricFacts = batch.Select(x => x.Fact).ToArray(),
            MetricInputs = batch,
        };
        await processing.CommitAsync(Commit(previous, inputs), CancellationToken.None);

        var request = new MetricInputReadRequest(MetricInputStreamId.ForMachine(machine), null, 20);
        var before = await store.ReadAsync(request, CancellationToken.None);
        var restarted = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var restartedProcessing = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);
        Assert.Null(await restartedProcessing.ReadCheckpointAsync(selected, stream, CancellationToken.None));
        await restartedProcessing.CommitAsync(Commit(selected, inputs.Reverse().ToArray()), CancellationToken.None);
        foreach (var processor in new[] { previous, selected })
        {
            var checkpoint = await restartedProcessing.ReadCheckpointAsync(processor, stream, CancellationToken.None);
            Assert.NotNull(checkpoint);
            Assert.Equal(2UL, checkpoint.Position.Value);
        }

        var after = await restarted.ReadAsync(request, CancellationToken.None);
        Assert.Equal(6, after.Facts.Count);
        Assert.Equal(before.Facts.ToArray(), after.Facts.ToArray());
        Assert.Equal(243m, after.Facts.Where(x => x.Fact.Key == "quantity.part-count-increment").Sum(x => x.Fact.Value));
        Assert.Equal(238m, after.Facts.Where(x => x.Fact.Key == "quantity.good").Sum(x => x.Fact.Value));
        Assert.Equal(5m, after.Facts.Where(x => x.Fact.Key == "quantity.rejected").Sum(x => x.Fact.Value));

        var first = inputs[0];
        var conflict = new DurableMetricInputAppend(first.StreamId,
            first.Fact with { Value = 119m }, first.ShiftOccurrenceId, first.ProductionDayId);
        var failing = new ObservationProcessorId("conflicting-quantity");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            restartedProcessing.CommitAsync(Commit(failing, [conflict]), CancellationToken.None));
        Assert.Null(await restartedProcessing.ReadCheckpointAsync(failing, stream, CancellationToken.None));
        var final = await restarted.ReadAsync(request, CancellationToken.None);
        Assert.Equal(after.Facts.ToArray(), final.Facts.ToArray());
    }

    private static MachineId NewMachineId() => new(Guid.NewGuid());

    private static DurableMetricInputAppend CreateAppend(
        MachineId machineId,
        string factId,
        decimal value,
        int minute)
    {
        var siteId = new SiteId("SITE-1");
        var shiftId = new ShiftId("SHIFT-A");
        var scheduleId = new ShiftScheduleAssignmentId("SCHEDULE-A");
        var occurrenceStart =
            new DateTimeOffset(2026, 8, 27, 6, 0, 0, TimeSpan.Zero);
        var factStart = occurrenceStart.AddMinutes(minute);
        var fact = new DurableMetricInputFact
        {
            Id = new MetricInputFactId(factId),
            Key = "running-duration",
            Value = value,
            Unit = "seconds",
            StartsAtUtc = factStart,
            EndsAtUtc = factStart.AddMinutes(1),
            CompanyId = new CompanyId("COMP-1"),
            SiteId = siteId,
            ProductionLineId = new ProductionLineId("LINE-1"),
            MachineId = machineId,
            ShiftId = shiftId,
            ShiftScheduleAssignmentId = scheduleId,
        };

        return new DurableMetricInputAppend(
            MetricInputStreamId.ForMachine(machineId),
            fact,
            new ShiftOccurrenceId(
                siteId,
                scheduleId,
                shiftId,
                occurrenceStart,
                occurrenceStart.AddHours(8)),
            new ProductionDayId(
                siteId,
                new DateOnly(2026, 8, 27)));
    }
}
