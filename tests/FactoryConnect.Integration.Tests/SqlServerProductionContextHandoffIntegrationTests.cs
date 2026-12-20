using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerProductionContextHandoffIntegrationTests :
    IClassFixture<SqlServerTestDatabaseFixture>
{
    private readonly SqlServerTestDatabaseFixture _fixture;

    public SqlServerProductionContextHandoffIntegrationTests(
        SqlServerTestDatabaseFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AdmissionBoundaryPersistsWithCheckpointOnlyBatchAndRejectsReconfiguration()
    {
        var stream = new ObservationStreamId(new MachineId(Guid.NewGuid()), "moxa-admission");
        var processor = new ObservationProcessorId($"production-context:{Guid.NewGuid():N}");
        var start = DateTimeOffset.Parse("2026-10-25T07:30:00+05:30", System.Globalization.CultureInfo.InvariantCulture);
        var store = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);
        Assert.Null(await store.ReadCheckpointAsync(processor, stream, start, CancellationToken.None));
        await store.CommitAsync(new ProductionContextProcessingCommit
        {
            ProductionStartsAt = start,
            ExpectedCheckpoint = null,
            NextCheckpoint = new ObservationProcessingCheckpoint(processor, stream, new ObservationPosition(14)),
        }, CancellationToken.None);
        var restarted = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);
        var checkpoint = await restarted.ReadCheckpointAsync(processor, stream, start.ToUniversalTime(), CancellationToken.None);
        Assert.Equal(14UL, checkpoint!.Position.Value);
        await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.ReadCheckpointAsync(
            processor, stream, start.AddSeconds(1), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.ReadCheckpointAsync(
            processor, stream, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.CommitAsync(new ProductionContextProcessingCommit
        {
            ProductionStartsAt = start.AddSeconds(1),
            ExpectedCheckpoint = checkpoint,
            NextCheckpoint = new ObservationProcessingCheckpoint(processor, stream, new ObservationPosition(16)),
        }, CancellationToken.None));
        Assert.Equal(checkpoint, await restarted.ReadCheckpointAsync(processor, stream, start, CancellationToken.None));
    }

    [Fact]
    public async Task ConcurrentDifferentAdmissionBindingsHaveOneWinner()
    {
        var stream = new ObservationStreamId(new MachineId(Guid.NewGuid()), "moxa-admission-race");
        var processor = new ObservationProcessorId($"production-context:{Guid.NewGuid():N}");
        var start = new DateTimeOffset(2026, 10, 25, 2, 0, 0, TimeSpan.Zero);
        async Task<bool> Bind(DateTimeOffset value)
        {
            try
            {
                await new SqlServerProductionContextProcessingStore(_fixture.ConnectionString)
                    .ReadCheckpointAsync(processor, stream, value, CancellationToken.None);
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }
        var results = await Task.WhenAll(Bind(start), Bind(start.AddHours(1)));
        Assert.Single(results, result => result);
    }

    [Fact]
    public async Task ExistingUnboundedCheckpointRejectsNewBoundary()
    {
        var stream = new ObservationStreamId(new MachineId(Guid.NewGuid()), "existing-admission");
        var processor = new ObservationProcessorId($"production-context:{Guid.NewGuid():N}");
        var store = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);
        await store.CommitAsync(new ProductionContextProcessingCommit
        {
            ExpectedCheckpoint = null,
            NextCheckpoint = new ObservationProcessingCheckpoint(processor, stream, new ObservationPosition(1)),
        }, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadCheckpointAsync(
            processor, stream, DateTimeOffset.UtcNow, CancellationToken.None));
    }

    [Fact]
    public async Task ActivityOutputsPositionedFactAndCheckpointCommitTogether()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var streamId = new ObservationStreamId(machineId, "activity-source");
        var processorId = new ObservationProcessorId($"activity-{Guid.NewGuid():N}");
        var append = CreateAppend(machineId, "activity-fact", 10m, minute: 0);
        var context = CreateContext(machineId, "context-1", processorId, streamId, 1UL, minute: 0);
        var eligibility = CreateEligibility(machineId, "eligibility-1", context, minute: 0);
        var store = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);

        await store.CommitAsync(
            new ProductionContextProcessingCommit
            {
                ExpectedCheckpoint = null,
                NextCheckpoint = new ObservationProcessingCheckpoint(
                    processorId,
                    streamId,
                    new ObservationPosition(1)),
                ContextualizedActivity = [context],
                EligibilityIntervals = [eligibility],
                MetricFacts = [append.Fact],
                MetricInputs = [append],
            },
            CancellationToken.None);

        var checkpoint = await store.ReadCheckpointAsync(
            processorId,
            streamId,
            CancellationToken.None);
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var batch = await inputStore.ReadAsync(
            new MetricInputReadRequest(append.StreamId, null, 10),
            CancellationToken.None);

        Assert.Equal(1UL, checkpoint!.Position.Value);
        Assert.Single(batch.Facts);
        Assert.Equal(append.Fact, batch.Facts[0].Fact);
        Assert.True(await OutputExistsAsync(
            "dbo.ContextualizedActivityOutput",
            context.Id.Value));
        Assert.True(await OutputExistsAsync(
            "dbo.ProductionTimeEligibilityOutput",
            eligibility.Id.Value));
    }

    [Fact]
    public async Task DowntimeLineageReadsPersistedContextAndRejectsMissingOrForeignIdentity()
    {
        var machine = new MachineId(Guid.NewGuid());
        var stream = new ObservationStreamId(machine, "activity-lineage");
        var processor = new ObservationProcessorId($"lineage-{Guid.NewGuid():N}");
        var context = CreateContext(machine, $"context-{Guid.NewGuid():N}", processor, stream, 1UL, minute: 0);
        var append = CreateAppend(machine, $"fact-{Guid.NewGuid():N}", 60m, minute: 0);
        var fact = append.Fact with { SourceContextualizedActivityIntervalId = context.Id };
        var store = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);
        await store.CommitAsync(new ProductionContextProcessingCommit
        {
            ExpectedCheckpoint = null,
            NextCheckpoint = new ObservationProcessingCheckpoint(processor, stream, new ObservationPosition(1)),
            ContextualizedActivity = [context],
            MetricFacts = [fact],
            MetricInputs = [new DurableMetricInputAppend(append.StreamId, fact, append.ShiftOccurrenceId, append.ProductionDayId)]
        }, CancellationToken.None);
        var batch = await new SqlServerMetricInputStore(_fixture.ConnectionString).ReadAsync(
            new MetricInputReadRequest(append.StreamId, null, 10), CancellationToken.None);
        var input = Assert.Single(batch.Facts);
        var reader = new SqlServerDowntimeContextLineageReader(_fixture.ConnectionString);
        var actual = await reader.ReadAsync([input], CancellationToken.None);
        Assert.NotNull(actual);
        Assert.Equal(context, Assert.Single(actual));
        PositionedMetricInputFact WithFact(DurableMetricInputFact changed) =>
            new(input.StreamId,input.Position,changed,input.ShiftOccurrenceId,input.ProductionDayId);
        Assert.Null(await reader.ReadAsync([WithFact(fact with
        {
            SourceContextualizedActivityIntervalId = new ContextualizedActivityIntervalId("missing")
        })], CancellationToken.None));
        Assert.Null(await reader.ReadAsync([WithFact(fact with
        {
            CompanyId = new CompanyId("foreign-company")
        })], CancellationToken.None));
    }

    [Fact]
    public async Task QuantityOutputAndCheckpointCommitTogether()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var streamId = new ObservationStreamId(machineId, "quantity-source");
        var processorId = new ObservationProcessorId($"quantity-{Guid.NewGuid():N}");
        var append = CreateAppend(machineId, "quantity-fact", 1m, minute: 10);
        var store = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);

        await store.CommitAsync(
            new ProductionContextProcessingCommit
            {
                ExpectedCheckpoint = null,
                NextCheckpoint = new ObservationProcessingCheckpoint(
                    processorId,
                    streamId,
                    new ObservationPosition(1)),
                MetricFacts = [append.Fact],
                MetricInputs = [append],
            },
            CancellationToken.None);

        var checkpoint = await store.ReadCheckpointAsync(
            processorId,
            streamId,
            CancellationToken.None);
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var batch = await inputStore.ReadAsync(
            new MetricInputReadRequest(append.StreamId, null, 10),
            CancellationToken.None);

        Assert.Equal(1UL, checkpoint!.Position.Value);
        Assert.Single(batch.Facts);
        Assert.Equal(1UL, batch.Facts[0].Position.Value);
    }

    [Fact]
    public async Task FailureAfterPositionAllocationRollsBackFactAndCheckpoint()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var seedProcessor = new ObservationProcessorId($"seed-{Guid.NewGuid():N}");
        var seedStream = new ObservationStreamId(machineId, "seed-source");
        var seedContext = CreateContext(machineId, "shared-context", seedProcessor, seedStream, 1UL, minute: 20);
        var store = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);

        await store.CommitAsync(
            new ProductionContextProcessingCommit
            {
                ExpectedCheckpoint = null,
                NextCheckpoint = new ObservationProcessingCheckpoint(
                    seedProcessor,
                    seedStream,
                    new ObservationPosition(1)),
                ContextualizedActivity = [seedContext],
            },
            CancellationToken.None);

        var processorId = new ObservationProcessorId($"failing-{Guid.NewGuid():N}");
        var sourceStream = new ObservationStreamId(machineId, "failing-source");
        var append = CreateAppend(machineId, "rolled-back-fact", 5m, minute: 21);
        var conflictingContext = seedContext with { State = MachineState.Fault };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.CommitAsync(
                new ProductionContextProcessingCommit
                {
                    ExpectedCheckpoint = null,
                    NextCheckpoint = new ObservationProcessingCheckpoint(
                        processorId,
                        sourceStream,
                        new ObservationPosition(1)),
                    ContextualizedActivity = [conflictingContext],
                    MetricFacts = [append.Fact],
                    MetricInputs = [append],
                },
                CancellationToken.None));

        var checkpoint = await store.ReadCheckpointAsync(
            processorId,
            sourceStream,
            CancellationToken.None);
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var batch = await inputStore.ReadAsync(
            new MetricInputReadRequest(append.StreamId, null, 10),
            CancellationToken.None);

        Assert.Null(checkpoint);
        Assert.Empty(batch.Facts);
    }

    [Fact]
    public async Task IdenticalReplayPreservesPositionAndConflictingReplayDoesNotAdvance()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var sourceStream = new ObservationStreamId(machineId, "replay-source");
        var processorId = new ObservationProcessorId($"replay-{Guid.NewGuid():N}");
        var append = CreateAppend(machineId, "replay-fact", 7m, minute: 30);
        var store = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);
        var firstCheckpoint = new ObservationProcessingCheckpoint(
            processorId,
            sourceStream,
            new ObservationPosition(1));

        await store.CommitAsync(
            new ProductionContextProcessingCommit
            {
                ExpectedCheckpoint = null,
                NextCheckpoint = firstCheckpoint,
                MetricFacts = [append.Fact],
                MetricInputs = [append],
            },
            CancellationToken.None);

        var secondCheckpoint = new ObservationProcessingCheckpoint(
            processorId,
            sourceStream,
            new ObservationPosition(2));
        await store.CommitAsync(
            new ProductionContextProcessingCommit
            {
                ExpectedCheckpoint = firstCheckpoint,
                NextCheckpoint = secondCheckpoint,
                MetricFacts = [append.Fact],
                MetricInputs = [append],
            },
            CancellationToken.None);

        var conflictingFact = append.Fact with { Value = 999m };
        var conflictingAppend = new DurableMetricInputAppend(
            append.StreamId,
            conflictingFact,
            append.ShiftOccurrenceId,
            append.ProductionDayId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.CommitAsync(
                new ProductionContextProcessingCommit
                {
                    ExpectedCheckpoint = secondCheckpoint,
                    NextCheckpoint = new ObservationProcessingCheckpoint(
                        processorId,
                        sourceStream,
                        new ObservationPosition(3)),
                    MetricFacts = [conflictingFact],
                    MetricInputs = [conflictingAppend],
                },
                CancellationToken.None));

        var restored = await store.ReadCheckpointAsync(
            processorId,
            sourceStream,
            CancellationToken.None);
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var batch = await inputStore.ReadAsync(
            new MetricInputReadRequest(append.StreamId, null, 10),
            CancellationToken.None);

        Assert.Equal(2UL, restored!.Position.Value);
        Assert.Single(batch.Facts);
        Assert.Equal(1UL, batch.Facts[0].Position.Value);
        Assert.Equal(7m, batch.Facts[0].Fact.Value);
    }

    [Fact]
    public async Task ActivityAndQuantityProgressIndependentlyOnOneDownstreamSequence()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var activityProcessor = new ObservationProcessorId($"activity-{Guid.NewGuid():N}");
        var quantityProcessor = new ObservationProcessorId($"quantity-{Guid.NewGuid():N}");
        var activityStream = new ObservationStreamId(machineId, "activity-source-independent");
        var quantityStream = new ObservationStreamId(machineId, "quantity-source-independent");
        var activityAppend = CreateAppend(machineId, "activity-sequence", 4m, minute: 40);
        var quantityAppend = CreateAppend(machineId, "quantity-sequence", 1m, minute: 41);
        var store = new SqlServerProductionContextProcessingStore(_fixture.ConnectionString);

        await store.CommitAsync(
            CreateMetricCommit(activityProcessor, activityStream, 10UL, activityAppend),
            CancellationToken.None);
        await store.CommitAsync(
            CreateMetricCommit(quantityProcessor, quantityStream, 20UL, quantityAppend),
            CancellationToken.None);

        var activityCheckpoint = await store.ReadCheckpointAsync(
            activityProcessor,
            activityStream,
            CancellationToken.None);
        var quantityCheckpoint = await store.ReadCheckpointAsync(
            quantityProcessor,
            quantityStream,
            CancellationToken.None);
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var batch = await inputStore.ReadAsync(
            new MetricInputReadRequest(activityAppend.StreamId, null, 10),
            CancellationToken.None);

        Assert.Equal(10UL, activityCheckpoint!.Position.Value);
        Assert.Equal(20UL, quantityCheckpoint!.Position.Value);
        Assert.Equal(2, batch.Facts.Count);
        Assert.Equal(1UL, batch.Facts[0].Position.Value);
        Assert.Equal(2UL, batch.Facts[1].Position.Value);
    }

    [Fact]
    public async Task DowntimeLineageReadsMultipleBatches()
    {
        var machine = new MachineId(Guid.NewGuid());
        var stream = new ObservationStreamId(machine,"batch-lineage");
        var processor = new ObservationProcessorId(
            $"lineage-{Guid.NewGuid():N}");

        var contexts = Enumerable.Range(1,129)
            .Select(i => CreateContext(
                machine,$"context-{Guid.NewGuid():N}",
                processor,stream,(ulong)i,minute: 0))
            .ToArray();

        var appends = contexts.Select(context =>
        {
            var append = CreateAppend(
                machine,$"fact-{Guid.NewGuid():N}",60m,minute: 0);

            var fact = append.Fact with
            {
                SourceContextualizedActivityIntervalId = context.Id
            };

            return new DurableMetricInputAppend(
                append.StreamId,fact,
                append.ShiftOccurrenceId,append.ProductionDayId);
        }).ToArray();

        var store = new SqlServerProductionContextProcessingStore(
            _fixture.ConnectionString);

        await store.CommitAsync(new ProductionContextProcessingCommit
        {
            ExpectedCheckpoint = null,
            NextCheckpoint = new ObservationProcessingCheckpoint(
                processor,stream,new ObservationPosition(129)),
            ContextualizedActivity = contexts,
            MetricFacts = appends.Select(x => x.Fact).ToArray(),
            MetricInputs = appends
        },CancellationToken.None);

        var batch = await new SqlServerMetricInputStore(
            _fixture.ConnectionString).ReadAsync(
                new MetricInputReadRequest(
                    appends[0].StreamId,null,200),
                CancellationToken.None);

        Assert.Equal(129,batch.Facts.Count);

        var inputs = batch.Facts.Reverse().ToArray();

        var reader = new SqlServerDowntimeContextLineageReader(
            _fixture.ConnectionString);

        var expectedById = contexts.ToDictionary(x => x.Id);

        var expected = inputs.Select(x =>
            expectedById[
                x.Fact.SourceContextualizedActivityIntervalId!.Value])
            .ToArray();

        var actual = await reader.ReadAsync(
            inputs,CancellationToken.None);

        Assert.NotNull(actual);
        Assert.Equal(expected,actual.ToArray());

        // Independently measure actual SqlClient command executions.
        using var counter = new CompletionAuthoritySqlCounter(
            _fixture.ConnectionString);

        var measuredReader = new SqlServerDowntimeContextLineageReader(
            counter.ConnectionString);

        foreach (var count in new[] { 0, 1, 10, 30, 66, 100, 127, 128, 129 })
        {
            var before = counter.Executions.Length;

            var selection = inputs.Take(count)
                .Concat(inputs.Take(count))
                .ToArray();

            var timer = System.Diagnostics.Stopwatch.StartNew();

            var measured = await measuredReader.ReadAsync(
                selection,CancellationToken.None);

            timer.Stop();

            Assert.NotNull(measured);
            Assert.Equal(
                expected.Take(count).ToArray(),
                measured.ToArray());

            var executions = counter.Executions
                .Skip(before)
                .ToArray();

            var expectedCommands = (count + 127) / 128;

            Assert.Equal(expectedCommands,executions.Length);

            Assert.All(executions,execution =>
            {
                Assert.False(execution.Failed);
                Assert.True(double.IsFinite(
                    execution.ElapsedMilliseconds));
                Assert.True(execution.ElapsedMilliseconds >= 0);
            });

            Assert.Equal(0,counter.PendingCount);
            Assert.Null(counter.ListenerError);

            Console.WriteLine(
                $"Context lineage SQL benchmark: " +
                $"DistinctContexts={count} " +
                $"References={selection.Length} " +
                $"Commands={executions.Length} " +
                $"ExpectedCommands={expectedCommands} " +
                $"SqlMs={executions.Sum(x => x.ElapsedMilliseconds):F3} " +
                $"WallMs={timer.Elapsed.TotalMilliseconds:F3}");
        }

        // Repeated references must not duplicate returned contexts.
        var repeated = inputs.Concat(inputs).ToArray();

        var deduplicated = await reader.ReadAsync(
            repeated,CancellationToken.None);

        Assert.NotNull(deduplicated);
        Assert.Equal(expected,deduplicated.ToArray());

        // Missing evidence in the second batch rejects the entire read.
        var last = inputs[^1];

        var missing = new PositionedMetricInputFact(
            last.StreamId,last.Position,
            last.Fact with
            {
                SourceContextualizedActivityIntervalId =
                    new ContextualizedActivityIntervalId(
                        $"missing-{Guid.NewGuid():N}")
            },
            last.ShiftOccurrenceId,last.ProductionDayId);

        var incomplete = inputs.Take(128).Append(missing).ToArray();

        Assert.Null(await reader.ReadAsync(
            incomplete,CancellationToken.None));

        // Ownership validation must also apply to later batches.
        var foreign = new PositionedMetricInputFact(
            last.StreamId,last.Position,
            last.Fact with
            {
                CompanyId = new CompanyId("foreign-company")
            },
            last.ShiftOccurrenceId,last.ProductionDayId);

        Assert.Null(await reader.ReadAsync(
            inputs.Take(128).Append(foreign).ToArray(),
            CancellationToken.None));

        // Missing lineage identity must fail closed.
        var missingIdentity = new PositionedMetricInputFact(
            last.StreamId,last.Position,
            last.Fact with
            {
                SourceContextualizedActivityIntervalId = null
            },
            last.ShiftOccurrenceId,last.ProductionDayId);

        Assert.Null(await reader.ReadAsync(
            [missingIdentity],CancellationToken.None));
    }

    [Fact]
    public async Task DowntimeLineageEmptySelectionReturnsEmpty()
    {
        var reader = new SqlServerDowntimeContextLineageReader(
            _fixture.ConnectionString);

        var result = await reader.ReadAsync(
            [],CancellationToken.None);

        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task DowntimeLineageHonorsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var reader = new SqlServerDowntimeContextLineageReader(
            _fixture.ConnectionString);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadAsync([],cancellation.Token));
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("payload-hash")]
    [InlineData("payload")]
    [InlineData("missing")]
    public async Task DowntimeLineageRejectsPersistedCorruption(
        string corruption)
    {
        var machine = new MachineId(Guid.NewGuid());
        var stream = new ObservationStreamId(
            machine,"corruption-lineage");

        var processor = new ObservationProcessorId(
            $"lineage-{Guid.NewGuid():N}");

        var context = CreateContext(
            machine,$"context-{Guid.NewGuid():N}",
            processor,stream,1UL,minute: 0);

        var append = CreateAppend(
            machine,$"fact-{Guid.NewGuid():N}",60m,minute: 0);

        var fact = append.Fact with
        {
            SourceContextualizedActivityIntervalId = context.Id
        };

        var store = new SqlServerProductionContextProcessingStore(
            _fixture.ConnectionString);

        await store.CommitAsync(new ProductionContextProcessingCommit
        {
            ExpectedCheckpoint = null,
            NextCheckpoint = new ObservationProcessingCheckpoint(
                processor,stream,new ObservationPosition(1)),
            ContextualizedActivity = [context],
            MetricFacts = [fact],
            MetricInputs =
            [
                new DurableMetricInputAppend(
                    append.StreamId,fact,
                    append.ShiftOccurrenceId,append.ProductionDayId)
            ]
        },CancellationToken.None);

        var batch = await new SqlServerMetricInputStore(
            _fixture.ConnectionString).ReadAsync(
                new MetricInputReadRequest(
                    append.StreamId,null,10),
                CancellationToken.None);

        var input = Assert.Single(batch.Facts);

        var reader = new SqlServerDowntimeContextLineageReader(
            _fixture.ConnectionString);

        var before = await reader.ReadAsync(
            [input],CancellationToken.None);

        Assert.NotNull(before);
        Assert.Equal(context,Assert.Single(before));

        await using var connection = _fixture.CreateConnection();
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();

        command.CommandText = corruption switch
        {
            "identity" => """
                UPDATE dbo.ContextualizedActivityOutput
                SET IdentityBinary = @ForeignIdentity
                WHERE IdentityHash = @Hash;
                """,

            "payload-hash" => """
                UPDATE dbo.ContextualizedActivityOutput
                SET PayloadHash = @ForeignHash
                WHERE IdentityHash = @Hash;
                """,

            "payload" => """
                UPDATE dbo.ContextualizedActivityOutput
                SET Payload = N'{}'
                WHERE IdentityHash = @Hash;
                """,

            "missing" => """
                DELETE FROM dbo.ContextualizedActivityOutput
                WHERE IdentityHash = @Hash;
                """,

            _ => throw new ArgumentOutOfRangeException(
                nameof(corruption))
        };

        var identity = OrdinalStringKeyCodec.Encode(
            context.Id.Value);

        command.Parameters.Add(
            "@Hash",SqlDbType.Binary,32).Value =
            System.Security.Cryptography.SHA256.HashData(identity);

        command.Parameters.Add(
            "@ForeignIdentity",SqlDbType.VarBinary,512).Value =
            OrdinalStringKeyCodec.Encode(
                $"foreign-{Guid.NewGuid():N}");

        command.Parameters.Add(
            "@ForeignHash",SqlDbType.Binary,32).Value =
            new byte[32];

        Assert.Equal(1,await command.ExecuteNonQueryAsync());

        Assert.Null(await reader.ReadAsync(
            [input],CancellationToken.None));
    }

    private static ProductionContextProcessingCommit CreateMetricCommit(
        ObservationProcessorId processorId,
        ObservationStreamId sourceStream,
        ulong checkpoint,
        DurableMetricInputAppend append) =>
        new()
        {
            ExpectedCheckpoint = null,
            NextCheckpoint = new ObservationProcessingCheckpoint(
                processorId,
                sourceStream,
                new ObservationPosition(checkpoint)),
            MetricFacts = [append.Fact],
            MetricInputs = [append],
        };

    private static DurableMetricInputAppend CreateAppend(
        MachineId machineId,
        string factId,
        decimal value,
        int minute)
    {
        var siteId = new SiteId("SITE-1");
        var shiftId = new ShiftId("SHIFT-A");
        var scheduleId = new ShiftScheduleAssignmentId("SCHEDULE-A");
        var occurrenceStart = new DateTimeOffset(2026, 8, 27, 6, 0, 0, TimeSpan.Zero);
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
            new ProductionDayId(siteId, new DateOnly(2026, 8, 27)));
    }

    private static ContextualizedActivityInterval CreateContext(
        MachineId machineId,
        string id,
        ObservationProcessorId processorId,
        ObservationStreamId streamId,
        ulong position,
        int minute)
    {
        var start = new DateTimeOffset(2026, 8, 27, 6, minute, 0, TimeSpan.Zero);
        return new ContextualizedActivityInterval
        {
            Id = new ContextualizedActivityIntervalId(id),
            SourceProcessorId = processorId,
            SourcePosition = new ObservationPosition(position),
            SourceStreamId = streamId,
            SourceInstanceId = 1,
            SourceSequence = position,
            CompanyId = new CompanyId("COMP-1"),
            SiteId = new SiteId("SITE-1"),
            ProductionLineId = new ProductionLineId("LINE-1"),
            MachineId = machineId,
            State = MachineState.Running,
            StartsAtUtc = start,
            EndsAtUtc = start.AddMinutes(1),
            ShiftId = new ShiftId("SHIFT-A"),
            ShiftScheduleAssignmentId = new ShiftScheduleAssignmentId("SCHEDULE-A"),
        };
    }

    private static ProductionTimeEligibilityInterval CreateEligibility(
        MachineId machineId,
        string id,
        ContextualizedActivityInterval context,
        int minute)
    {
        var start = new DateTimeOffset(2026, 8, 27, 6, minute, 0, TimeSpan.Zero);
        return new ProductionTimeEligibilityInterval
        {
            Id = new ProductionTimeEligibilityIntervalId(id),
            SourceContextualizedActivityIntervalId = context.Id,
            CompanyId = context.CompanyId,
            SiteId = context.SiteId,
            ProductionLineId = context.ProductionLineId,
            MachineId = machineId,
            State = context.State,
            ShiftId = context.ShiftId,
            ShiftScheduleAssignmentId = context.ShiftScheduleAssignmentId,
            StartsAtUtc = start,
            EndsAtUtc = start.AddMinutes(1),
            IsPlannedProductionTime = true,
        };
    }

    private async Task<bool> OutputExistsAsync(string tableName, string identity)
    {
        await using var connection = _fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT_BIG(1) FROM {tableName} WHERE IdentityBinary = @Identity;";
        command.Parameters.Add("@Identity", SqlDbType.VarBinary, 512).Value =
            OrdinalStringKeyCodec.Encode(identity);
        var count = Convert.ToInt64(
            await command.ExecuteScalarAsync(),
            System.Globalization.CultureInfo.InvariantCulture);
        return count == 1;
    }
}
