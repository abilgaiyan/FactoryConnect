using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerMetricAggregationStoreIntegrationTests :
    IClassFixture<SqlServerTestDatabaseFixture>
{
    private readonly SqlServerTestDatabaseFixture _fixture;
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public SqlServerMetricAggregationStoreIntegrationTests(SqlServerTestDatabaseFixture fixture, Xunit.Abstractions.ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task DowntimeShiftBatchPreservesExactCuts()
    {

        var machine = new MachineId(Guid.NewGuid());
        var stream = MetricInputStreamId.ForMachine(machine);

        var processor = new MetricAggregationProcessorId(
            $"downtime-batch-{Guid.NewGuid():N}");

        var inputStore = new SqlServerMetricInputStore(
            _fixture.ConnectionString);

        var store = new SqlServerMetricAggregationStore(
            _fixture.ConnectionString);

        var site = new SiteId("SITE-1");

        var start = new DateTimeOffset(
            2026,8,27,6,0,0,TimeSpan.Zero);

        var shifts = Enumerable.Range(0,130)
            .Select(i => new ShiftOccurrenceId(
                site,
                new ShiftScheduleAssignmentId("SCHEDULE-A"),
                new ShiftId("SHIFT-A"),
                start.AddDays(i),
                start.AddDays(i).AddHours(8)))
            .ToArray();

        async Task<PositionedMetricInputFact[]> AppendAsync(
            int index)
        {
            var shift = shifts[index];

            var day = new ProductionDayId(
                site,DateOnly.FromDateTime(
                    shift.StartsAtUtc.UtcDateTime));

            var context = new ContextualizedActivityIntervalId(
                Guid.NewGuid().ToString("D"));

            var eligibility = new ProductionTimeEligibilityIntervalId(
                Guid.NewGuid().ToString("D"));

            var facts = new List<PositionedMetricInputFact>();

            foreach (var key in new[]
            {
                MetricInputFactKeys.PlannedProductionDuration,
                MetricInputFactKeys.StoppedDuration
            })
            {
                var fact = new DurableMetricInputFact
                {
                    Id = new MetricInputFactId(
                        Guid.NewGuid().ToString("D")),
                    Key = key,
                    Value = 60m,
                    Unit = MetricInputFactUnits.Seconds,
                    StartsAtUtc = shift.StartsAtUtc,
                    EndsAtUtc = shift.StartsAtUtc.AddMinutes(1),
                    CompanyId = new CompanyId("COMP-1"),
                    SiteId = site,
                    MachineId = machine,
                    ShiftId = shift.ShiftId,
                    ShiftScheduleAssignmentId =
                        shift.ShiftScheduleAssignmentId,
                    IsPlannedProductionTime = true,
                    PlannedProductionScheduleAssignmentId =
                        new PlannedProductionScheduleAssignmentId("plan"),
                    SourceContextualizedActivityIntervalId = context,
                    SourceEligibilityIntervalId = eligibility
                };

                facts.Add(await inputStore.AppendAsync(
                    new DurableMetricInputAppend(
                        stream,fact,shift,day),
                    CancellationToken.None));
            }

            return facts.ToArray();
        }

        var initial = await AppendAsync(0);

        var firstRevision = new MetricAggregationCheckpoint(
            processor,stream,initial[^1].Position);

        await store.CommitAsync(
            new MetricAggregationCommit(
                processor,null,firstRevision,initial),
            CancellationToken.None);

        var additional = new List<PositionedMetricInputFact>();

        for (var i = 1; i < 129; i++)
            additional.AddRange(await AppendAsync(i));

        var latestRevision = new MetricAggregationCheckpoint(
            processor,stream,additional[^1].Position);

        await store.CommitAsync(
            new MetricAggregationCommit(
                processor,firstRevision,latestRevision,additional),
            CancellationToken.None);

        // Extend the historical cut with evidence that must not
        // contribute to planned downtime reconciliation.
        var mixedFacts = new List<PositionedMetricInputFact>();

        foreach (var original in initial)
        {
            var unplanned = original.Fact with
            {
                Id = new MetricInputFactId(
                    Guid.NewGuid().ToString("D")),
                IsPlannedProductionTime = false,
                PlannedProductionScheduleAssignmentId = null
            };

            mixedFacts.Add(await inputStore.AppendAsync(
                new DurableMetricInputAppend(
                    stream,unplanned,
                    original.ShiftOccurrenceId,
                    original.ProductionDayId),
                CancellationToken.None));
        }

        var quantity = initial[0].Fact with
        {
            Id = new MetricInputFactId(
                Guid.NewGuid().ToString("D")),
            Key = MetricInputFactKeys.PartCountIncrement,
            Value = 5m,
            Unit = "count",
            SourceContextualizedActivityIntervalId = null,
            SourceEligibilityIntervalId = null,
            SourceQuantityEvidenceId =
                new ProductionQuantityEvidenceId(
                    Guid.NewGuid().ToString("D"))
        };

        mixedFacts.Add(await inputStore.AppendAsync(
            new DurableMetricInputAppend(
                stream,quantity,
                initial[0].ShiftOccurrenceId,
                initial[0].ProductionDayId),
            CancellationToken.None));

        var mixedRevision = new MetricAggregationCheckpoint(
            processor,stream,mixedFacts[^1].Position);

        await store.CommitAsync(
            new MetricAggregationCommit(
                processor,latestRevision,mixedRevision,mixedFacts),
            CancellationToken.None);

        var mixedSelection = shifts.Reverse()
            .Append(shifts[0])
            .ToArray();

        var mixedUnfiltered =
            await store.ReadShiftDowntimeFactsManyAsync(
                mixedRevision,mixedSelection,
                CancellationToken.None,
                filterDurationInSql: false);

        var mixedFiltered =
            await store.ReadShiftDowntimeFactsManyAsync(
                mixedRevision,mixedSelection,
                CancellationToken.None,
                filterDurationInSql: true);

        Assert.Equal(mixedSelection.Length,mixedFiltered.Count);
        Assert.Equal(mixedUnfiltered.Count,mixedFiltered.Count);

        var excludedPositions = mixedFacts
            .Select(x => x.Position)
            .ToHashSet();

        for (var i = 0; i < mixedSelection.Length; i++)
        {
            var expected = await store.ReadShiftDowntimeFactsAsync(
                latestRevision,mixedSelection[i],
                CancellationToken.None);

            Assert.Equal(
                expected.ToArray(),mixedUnfiltered[i].ToArray());

            Assert.Equal(
                expected.ToArray(),mixedFiltered[i].ToArray());

            Assert.All(mixedFiltered[i],fact =>
            {
                Assert.True(fact.Fact.IsPlannedProductionTime == true);
                Assert.DoesNotContain(
                    fact.Position,excludedPositions);
            });
        }

        Console.WriteLine(
            $"Mixed duration evidence qualification: " +
            $"Revision={mixedRevision.Position} " +
            $"ExcludedFacts={mixedFacts.Count} " +
            $"ReturnedFacts={mixedFiltered.Sum(x => x.Count)} " +
            $"Result=PASS");


        var requested = shifts.Reverse()
            .Append(shifts[0])
            .ToArray();

        var historical = await store.ReadShiftDowntimeFactsManyAsync(
            firstRevision,requested,CancellationToken.None);

        Assert.Equal(requested.Length,historical.Count);

        for (var i = 0; i < requested.Length; i++)
        {
            if (requested[i] == shifts[0])
                Assert.Equal(initial,historical[i].ToArray());
            else
                Assert.Empty(historical[i]);
        }

        var latest = await store.ReadShiftDowntimeFactsManyAsync(
            latestRevision,requested,CancellationToken.None);

        Assert.Equal(requested.Length,latest.Count);

        for (var i = 0; i < requested.Length; i++)
        {
            var expected = await store.ReadShiftDowntimeFactsAsync(
                latestRevision,requested[i],
                CancellationToken.None);

            Assert.Equal(expected.ToArray(),latest[i].ToArray());

            if (requested[i] == shifts[129])
                Assert.Empty(latest[i]);
            else
                Assert.Equal(2,latest[i].Count);
        }

        foreach (var revision in new[]
        {
            firstRevision,
            latestRevision
        })
        {
            foreach (var count in new[]
            {
                0,1,10,66,127,128,129,130
            })
            {
                var selection = shifts.Take(count)
                    .Reverse()
                    .Concat(shifts.Take(count))
                    .ToArray();

                var unfiltered =
                    await store.ReadShiftDowntimeFactsManyAsync(
                        revision,selection,CancellationToken.None,
                        filterDurationInSql: false);

                var filtered =
                    await store.ReadShiftDowntimeFactsManyAsync(
                        revision,selection,CancellationToken.None,
                        filterDurationInSql: true);

                Assert.Equal(selection.Length,filtered.Count);
                Assert.Equal(unfiltered.Count,filtered.Count);

                for (var i = 0; i < filtered.Count; i++)
                {
                    Assert.Equal(
                        unfiltered[i].ToArray(),
                        filtered[i].ToArray());
                }

                Console.WriteLine(
                    $"Duration filter equivalence: " +
                    $"Revision={revision.Position} " +
                    $"DistinctShifts={count} " +
                    $"Requests={selection.Length} " +
                    $"Facts={filtered.Sum(x => x.Count)} " +
                    $"Result=PASS");
            }
        }


        using var counter = new CompletionAuthoritySqlCounter(
            _fixture.ConnectionString);

        var measuredStore = new SqlServerMetricAggregationStore(
            counter.ConnectionString);

        var singleTimer = System.Diagnostics.Stopwatch.StartNew();

        var expectedResults =
            new List<IReadOnlyList<PositionedMetricInputFact>>();

        foreach (var shift in shifts.Take(129))
        {
            expectedResults.Add(
                await measuredStore.ReadShiftDowntimeFactsAsync(
                    latestRevision,shift,CancellationToken.None));
        }

        singleTimer.Stop();

        var singleCommands = counter.Executions.Length;

        Assert.True(singleCommands > 0);

        Console.WriteLine(
            $"Duration facts SQL baseline: " +
            $"Shifts=129 Commands={singleCommands} " +
            $"WallMs={singleTimer.Elapsed.TotalMilliseconds:F3}");

        int? authorityCommands = null;

        foreach (var count in new[]
        {
            0,1,10,30,66,100,127,128,129
        })
        {
            var before = counter.Executions.Length;

            var selection = shifts.Take(count)
                .Concat(shifts.Take(count))
                .ToArray();

            var timer = System.Diagnostics.Stopwatch.StartNew();

            var measured =
                await measuredStore.ReadShiftDowntimeFactsManyAsync(
                    latestRevision,selection,CancellationToken.None);

            timer.Stop();

            Assert.Equal(selection.Length,measured.Count);

            for (var i = 0; i < measured.Count; i++)
            {
                Assert.Equal(
                    expectedResults[i % count].ToArray(),
                    measured[i].ToArray());
            }

            var executions = counter.Executions
                .Skip(before)
                .ToArray();

            var commands = executions.Length;

            if (count == 0)
            {
                Assert.Equal(0,commands);
            }
            else
            {
                authorityCommands ??= commands - 1;

                Assert.True(authorityCommands.Value >= 0);

                Assert.Equal(
                    authorityCommands.Value + (count + 127) / 128,
                    commands);
            }

            Assert.All(executions,x => Assert.False(x.Failed));

            Assert.Equal(0,counter.PendingCount);
            Assert.Null(counter.ListenerError);

            Console.WriteLine(
                $"Duration facts SQL benchmark: " +
                $"DistinctShifts={count} " +
                $"Requests={selection.Length} " +
                $"Commands={commands} " +
                $"AuthorityCommands={authorityCommands} " +
                $"SqlMs={executions.Sum(x => x.ElapsedMilliseconds):F3} " +
                $"WallMs={timer.Elapsed.TotalMilliseconds:F3}");

            if (count == 129)
            {
                Assert.True(commands < singleCommands);

                var reduction =
                    100d * (singleCommands - commands) /
                    singleCommands;

                Console.WriteLine(
                    $"Duration facts SQL reduction: " +
                    $"Single={singleCommands} Batch={commands} " +
                    $"Reduction={reduction:F2}%");
            }
        }

        // Force historical contribution retrieval across
        // the 2,048-row SQL pagination boundary.
        var paginationFacts =
            new List<PositionedMetricInputFact>();

        for (var i = 0; i < 2050; i++)
        {
            var original = initial[i % initial.Length];

            var fact = original.Fact with
            {
                Id = new MetricInputFactId(
                    Guid.NewGuid().ToString("D"))
            };

            paginationFacts.Add(
                await inputStore.AppendAsync(
                    new DurableMetricInputAppend(
                        stream,fact,
                        original.ShiftOccurrenceId,
                        original.ProductionDayId),
                    CancellationToken.None));
        }

        var paginationRevision =
            new MetricAggregationCheckpoint(
                processor,stream,paginationFacts[^1].Position);

        await store.CommitAsync(
            new MetricAggregationCommit(
                processor,mixedRevision,
                paginationRevision,paginationFacts),
            CancellationToken.None);

        var expectedPagination = initial
            .Concat(paginationFacts)
            .OrderBy(x => x.Position)
            .ToArray();

        var paginationSelection = new[]
        {
            shifts[0],
            shifts[129],
            shifts[0]
        };

        foreach (var filter in new[] { false,true })
        {
            var before = counter.Executions.Length;

            var timer =
                System.Diagnostics.Stopwatch.StartNew();

            var result =
                await measuredStore.ReadShiftDowntimeFactsManyAsync(
                    paginationRevision,
                    paginationSelection,
                    CancellationToken.None,
                    filterDurationInSql: filter);

            timer.Stop();

            Assert.Equal(3,result.Count);

            Assert.Equal(2052,result[0].Count);
            Assert.Empty(result[1]);
            Assert.Equal(2052,result[2].Count);

            Assert.Equal(
                expectedPagination,result[0].ToArray());

            Assert.Equal(
                expectedPagination,result[2].ToArray());

            Assert.Equal(
                2052,
                result[0].Select(x => x.Position)
                    .Distinct().Count());

            var executions = counter.Executions
                .Skip(before)
                .ToArray();

            Assert.Equal(5,executions.Length);

            for (var commandIndex = 0;
                commandIndex < executions.Length;
                commandIndex++)
            {
                var execution = executions[commandIndex];

                Console.WriteLine(
                    $"Duration pagination SQL command: " +
                    $"Filter={filter} " +
                    $"Command={commandIndex + 1} " +
                    $"ElapsedMs={execution.ElapsedMilliseconds:F3} " +
                    $"Failed={execution.Failed}");
            }


            Assert.All(
                executions,x => Assert.False(x.Failed));

            Assert.Equal(0,counter.PendingCount);
            Assert.Null(counter.ListenerError);

            Console.WriteLine(
                $"Duration pagination qualification: " +
                $"Filter={filter} " +
                $"Revision={paginationRevision.Position} " +
                $"UniqueFacts={result[0].Count} " +
                $"Commands={executions.Length} " +
                $"SqlMs={executions.Sum(x => x.ElapsedMilliseconds):F3} " +
                $"WallMs={timer.Elapsed.TotalMilliseconds:F3} " +
                $"Result=PASS");
        }

        // Later commits must not alter an earlier cut.
        var originalCut =
            await store.ReadShiftDowntimeFactsManyAsync(
                firstRevision,new[] { shifts[0] },
                CancellationToken.None,
                filterDurationInSql: true);

        Assert.Equal(initial,originalCut[0].ToArray());


        Assert.All(counter.Executions,x => Assert.False(x.Failed));


        Assert.Empty(await store.ReadShiftDowntimeFactsManyAsync(
            latestRevision,[],CancellationToken.None));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.ReadShiftDowntimeFactsManyAsync(
                latestRevision,requested,cancellation.Token));
    }


    [Fact]
    public async Task QuantityShiftBatchPreservesExactCutsAndCanonicalEvidence()
    {
        var machine = new MachineId(Guid.NewGuid());
        var stream = MetricInputStreamId.ForMachine(machine);
        var processor = new MetricAggregationProcessorId($"quantity-batch-{Guid.NewGuid():N}");
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var store = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var site = new SiteId("SITE-1");
        var start = new DateTimeOffset(2026, 8, 27, 6, 0, 0, TimeSpan.Zero);
        var shifts = Enumerable.Range(0, 129).Select(i => new ShiftOccurrenceId(site,
            new ShiftScheduleAssignmentId("SCHEDULE-A"), new ShiftId("SHIFT-A"),
            start.AddDays(i), start.AddDays(i).AddHours(8))).ToArray();

        async Task<PositionedMetricInputFact[]> AppendQuantityAsync(int index, decimal produced, string source)
        {
            var shift = shifts[index];
            var day = new ProductionDayId(site, DateOnly.FromDateTime(shift.StartsAtUtc.UtcDateTime));
            var facts = new List<PositionedMetricInputFact>();
            foreach (var (key, value) in new[] { (MetricInputFactKeys.PartCountIncrement, produced),
                (MetricInputFactKeys.GoodQuantity, produced), (MetricInputFactKeys.RejectedQuantity, 0m) })
            {
                var fact = new DurableMetricInputFact
                {
                    Id = new MetricInputFactId(Guid.NewGuid().ToString("D")), Key = key, Value = value,
                    Unit = MetricInputFactUnits.Count, StartsAtUtc = shift.StartsAtUtc, EndsAtUtc = shift.StartsAtUtc,
                    CompanyId = new CompanyId("COMP-1"), SiteId = site, MachineId = machine,
                    ShiftId = shift.ShiftId, ShiftScheduleAssignmentId = shift.ShiftScheduleAssignmentId,
                    PartId = new PartId("part"), OperationId = new OperationId("operation"),
                    IsPlannedProductionTime = true, PlannedProductionScheduleAssignmentId = new PlannedProductionScheduleAssignmentId("plan"),
                    SourceQuantityEvidenceId = new ProductionQuantityEvidenceId(source),
                };
                facts.Add(await inputStore.AppendAsync(new DurableMetricInputAppend(stream, fact, shift, day), CancellationToken.None));
            }
            return facts.ToArray();
        }

        var first = await AppendQuantityAsync(0, 12m, $"source-{Guid.NewGuid():N}");
        var a1 = new MetricAggregationCheckpoint(processor, stream, first[^1].Position);
        await store.CommitAsync(new MetricAggregationCommit(processor, null, a1, first), CancellationToken.None);
        var second = await AppendQuantityAsync(128, 0m, $"supervisor-publication:{Guid.NewGuid():D}");
        var a2 = new MetricAggregationCheckpoint(processor, stream, second[^1].Position);
        await store.CommitAsync(new MetricAggregationCommit(processor, a1, a2, second), CancellationToken.None);

        var requested = shifts.Append(shifts[0]).ToArray();
        var batch = await store.ReadProductionQuantityShiftCutsAsync(a2, machine, requested);
        Assert.Equal(requested.Length, batch.Count);
        for (var i = 0; i < requested.Length; i++)
        {
            Assert.Equal(a2, batch[i].AggregationCheckpoint);
            Assert.Equal(new OperationalMetricPeriodId.Shift(requested[i]), batch[i].PeriodId);
            if (i != 0 && i != 128 && i != 129)
                Assert.Empty(batch[i].Sources);
        }
        foreach (var i in new[] { 0, 1, 127, 128, 129 })
        {
            var single = await store.ReadProductionQuantitySourceCutAsync(a2, machine,
                new OperationalMetricPeriodId.Shift(requested[i]));
            Assert.Equal(single.Sources.Count, batch[i].Sources.Count);
            for (var j = 0; j < single.Sources.Count; j++)
            {
                var expected = single.Sources[j];
                var actual = batch[i].Sources[j];
                Assert.Equal(expected.Evidence, actual.Evidence);
                Assert.Equal(expected.ShiftOccurrenceId, actual.ShiftOccurrenceId);
                Assert.Equal(expected.ProductionDayId, actual.ProductionDayId);
                Assert.Equal(expected.ContributingPositions.ToArray(), actual.ContributingPositions.ToArray());
            }
        }
        Assert.Equal(12, Assert.Single(batch[0].Sources).Evidence.PartCountIncrement);
        Assert.Equal(0, Assert.Single(batch[128].Sources).Evidence.PartCountIncrement);
        var historical = await store.ReadProductionQuantityShiftCutsAsync(a1, machine, [shifts[128], shifts[0]]);
        Assert.Empty(historical[0].Sources);
        Assert.Equal(a1, historical[1].AggregationCheckpoint);
        Assert.Equal(12, Assert.Single(historical[1].Sources).Evidence.PartCountIncrement);
        Assert.Empty(await store.ReadProductionQuantityShiftCutsAsync(a2, machine, []));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            _ = await store.ReadProductionQuantityShiftCutsAsync(a2, new MachineId(Guid.NewGuid()), [shifts[0]]);
        });
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            _ = await store.ReadProductionQuantityShiftCutsAsync(a2, machine, [shifts[0]], cancelled.Token);
        });

        var rejection = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            _ = await AppendQuantityAsync(128, 1m, $"source-{Guid.NewGuid():N}");
        });
        Assert.Contains("Overlapping supervisor and other production quantity evidence", rejection.Message);

        var retainedSingle = await store.ReadProductionQuantitySourceCutAsync(
            a2, machine, new OperationalMetricPeriodId.Shift(shifts[128]));
        Assert.Equal(0, Assert.Single(retainedSingle.Sources).Evidence.PartCountIncrement);

        var retained = await store.ReadProductionQuantityShiftCutsAsync(a2, machine, [shifts[128]]);
        Assert.Equal(0, Assert.Single(Assert.Single(retained).Sources).Evidence.PartCountIncrement);

        foreach (var population in new[] { 1, 10, 25, 50, 100, 129 })
        {
            var selectedShifts = shifts.Take(population).ToArray();

            using var singleCounter = new CompletionAuthoritySqlCounter(
                _fixture.ConnectionString);

            using var batchCounter = new CompletionAuthoritySqlCounter(
                _fixture.ConnectionString);

            var singleStore = new SqlServerMetricAggregationStore(
                singleCounter.ConnectionString);

            var batchStore = new SqlServerMetricAggregationStore(
                batchCounter.ConnectionString);

            var expectedCuts = new List<ProductionQuantitySourceCut>();

            foreach (var selectedShift in selectedShifts)
            {
                expectedCuts.Add(
                    await singleStore.ReadProductionQuantitySourceCutAsync(
                        a2, machine,
                        new OperationalMetricPeriodId.Shift(selectedShift)));
            }

            var actualCuts = await batchStore.ReadProductionQuantityShiftCutsAsync(
                a2, machine, selectedShifts);

            Assert.Equal(expectedCuts.Count, actualCuts.Count);

            for (var i = 0; i < expectedCuts.Count; i++)
            {
                Assert.Equal(
                    System.Text.Json.JsonSerializer.Serialize(expectedCuts[i]),
                    System.Text.Json.JsonSerializer.Serialize(actualCuts[i]));
            }

            var singleExecutions = singleCounter.Executions;
            var batchExecutions = batchCounter.Executions;

            Assert.NotEmpty(singleExecutions);
            Assert.NotEmpty(batchExecutions);

            Assert.All(singleExecutions, execution =>
                Assert.False(execution.Failed));

            Assert.All(batchExecutions, execution =>
                Assert.False(execution.Failed));

            Assert.Equal(0, singleCounter.PendingCount);
            Assert.Equal(0, batchCounter.PendingCount);
            Assert.Null(singleCounter.ListenerError);
            Assert.Null(batchCounter.ListenerError);

            if (population > 1)
                Assert.True(batchExecutions.Length < singleExecutions.Length);

            var reduction = 100d *
                (singleExecutions.Length - batchExecutions.Length) /
                singleExecutions.Length;

            _output.WriteLine(
                $"Distinct shift SQL benchmark: Shifts={population} " +
                $"SingleCommands={singleExecutions.Length} " +
                $"BatchCommands={batchExecutions.Length} " +
                $"Reduction={reduction:F2}% " +
                $"SingleSqlMs={singleExecutions.Sum(x => x.ElapsedMilliseconds):F3} " +
                $"BatchSqlMs={batchExecutions.Sum(x => x.ElapsedMilliseconds):F3} " +
                $"EvidenceBearingShifts={actualCuts.Count(x => x.Sources.Count > 0)}");
        }


        // Corrupt only the later quantity fact in this disposable fixture.
        await using var connection = new SqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();

        await using var update = connection.CreateCommand();
        update.CommandText = """
            UPDATE dbo.MetricInputFact
            SET MetricValue = @Value
            WHERE MachineId = @MachineId
              AND Position = @Position
              AND MetricValue = @ExpectedValue;
            """;

        update.Parameters.Add("@MachineId",
            System.Data.SqlDbType.UniqueIdentifier).Value = machine.Value;
        update.Parameters.Add("@Position",
            System.Data.SqlDbType.Decimal).Value = (decimal)second[0].Position.Value;
        update.Parameters["@Position"].Precision = 20;
        update.Parameters["@Position"].Scale = 0;

        var value = update.Parameters.Add("@Value",
            System.Data.SqlDbType.NVarChar, 64);
        var expectedValueParameter = update.Parameters.Add("@ExpectedValue",
            System.Data.SqlDbType.NVarChar, 64);

        foreach (var invalid in new[] { "-1", "0.5", "2147483648" })
        {
            value.Value = invalid;
            expectedValueParameter.Value = "0";

            Assert.Equal(1, await update.ExecuteNonQueryAsync());

            try
            {
                await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                {
                    _ = await store.ReadProductionQuantitySourceCutAsync(
                        a2, machine, new OperationalMetricPeriodId.Shift(shifts[128]));
                });

                await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                {
                    _ = await store.ReadProductionQuantityShiftCutsAsync(
                        a2, machine, [shifts[0], shifts[128]]);
                });

                var earlier = await store.ReadProductionQuantityShiftCutsAsync(
                    a1, machine, [shifts[0], shifts[128]]);

                Assert.Equal(12, Assert.Single(earlier[0].Sources).Evidence.PartCountIncrement);
                Assert.Empty(earlier[1].Sources);

                var unaffected = await store.ReadProductionQuantityShiftCutsAsync(
                    a2, machine, [shifts[0]]);

                Assert.Equal(12, Assert.Single(Assert.Single(unaffected).Sources).Evidence.PartCountIncrement);
            }
            finally
            {
                value.Value = "0";
                expectedValueParameter.Value = invalid;
                Assert.Equal(1, await update.ExecuteNonQueryAsync());
            }

            var restored = await store.ReadProductionQuantityShiftCutsAsync(
                a2, machine, [shifts[0], shifts[128]]);

            Assert.Equal(12, Assert.Single(restored[0].Sources).Evidence.PartCountIncrement);
            Assert.Equal(0, Assert.Single(restored[1].Sources).Evidence.PartCountIncrement);
        }
    }

    [Fact]
    public async Task AggregationPublicationTransactionCreatesFkBackedEmptyReferenceTimeCut()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var input = await new SqlServerMetricInputStore(_fixture.ConnectionString).AppendAsync(CreateAppend(machineId, $"empty-cut-{Guid.NewGuid():N}", 1m, 0), CancellationToken.None);
        var processorId = new MetricAggregationProcessorId($"empty-cut-{Guid.NewGuid():N}");
        var revision = new MetricAggregationCheckpoint(processorId, input.StreamId, input.Position);
        await new SqlServerMetricAggregationStore(_fixture.ConnectionString).CommitAsync(new MetricAggregationCommit(processorId, null, revision, [input]), CancellationToken.None);

        await using var connection = new SqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT_BIG(*)
            FROM dbo.ProductionReferenceTimePublicationCut c
            JOIN dbo.MetricAggregationRevision a
              ON a.MetricAggregationProcessorRowId = c.MetricAggregationProcessorRowId
             AND a.Position = c.MetricAggregationPosition
            JOIN dbo.ProductionReferenceTimeRevision r
              ON r.MetricAggregationProcessorRowId = c.MetricAggregationProcessorRowId
             AND r.ProductionReferenceTimeRevision = c.ProductionReferenceTimeRevision
            JOIN dbo.MetricAggregationProcessor p
              ON p.MetricAggregationProcessorRowId = c.MetricAggregationProcessorRowId
            WHERE p.ProcessorKey = @ProcessorId AND c.MetricAggregationPosition = @Position
              AND r.ProductionReferenceTimeRevision = 0;
            """;
        command.Parameters.AddWithValue("@ProcessorId", processorId.Value);
        command.Parameters.AddWithValue("@Position", (decimal)revision.Position.Value);
        Assert.Equal(1L, (long)(await command.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task OutcomeSourceCannotBeRepublishedAtALaterReferenceTimeRevision()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var input = await new SqlServerMetricInputStore(_fixture.ConnectionString).AppendAsync(CreateAppend(machineId, $"source-replay-{Guid.NewGuid():N}", 1m, 0), CancellationToken.None);
        var processorId = new MetricAggregationProcessorId($"source-replay-{Guid.NewGuid():N}");
        await new SqlServerMetricAggregationStore(_fixture.ConnectionString).CommitAsync(new MetricAggregationCommit(processorId, null, new MetricAggregationCheckpoint(processorId, input.StreamId, input.Position), [input]), CancellationToken.None);

        await using var connection = new SqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @ProcessorRowId bigint = (
                SELECT MetricAggregationProcessorRowId
                FROM dbo.MetricAggregationProcessor WHERE ProcessorKey = @ProcessorId
            );
            DECLARE @First decimal(20,0);
            SELECT @First = MAX(ProductionReferenceTimeRevision) + 1
            FROM dbo.ProductionReferenceTimeRevision WITH (UPDLOCK, HOLDLOCK)
            WHERE MetricAggregationProcessorRowId = @ProcessorRowId;
            INSERT INTO dbo.ProductionReferenceTimeRevision
                (MetricAggregationProcessorRowId, ProductionReferenceTimeRevision)
            VALUES (@ProcessorRowId, @First), (@ProcessorRowId, @First + 1);
            INSERT INTO dbo.ProductionReferenceTimeOutcome
                (MetricAggregationProcessorRowId, ProductionReferenceTimeRevision, SourceQuantityEvidenceId, CompanyId, SiteId, MachineId,
                 ShiftOccurrenceSiteId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc, ShiftEndsAtUtc, ProductionDaySiteId,
                 ProductionBusinessDate, OccurredAtUtc, ProducedQuantity, ProductionStandardAuthorityRevision, ResolutionStatus)
            VALUES
                (@ProcessorRowId, @First, @SourceId, N'company', N'site', @MachineId, N'site', N'schedule', N'shift',
                 '2026-09-26T00:00:00+00:00', '2026-09-26T08:00:00+00:00', N'site', '2026-09-26', '2026-09-26T00:01:00+00:00', 1, 0, 2);
            INSERT INTO dbo.ProductionReferenceTimeOutcome
                (MetricAggregationProcessorRowId, ProductionReferenceTimeRevision, SourceQuantityEvidenceId, CompanyId, SiteId, MachineId,
                 ShiftOccurrenceSiteId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc, ShiftEndsAtUtc, ProductionDaySiteId,
                 ProductionBusinessDate, OccurredAtUtc, ProducedQuantity, ProductionStandardAuthorityRevision, ResolutionStatus)
            VALUES
                (@ProcessorRowId, @First + 1, @SourceId, N'company', N'site', @MachineId, N'site', N'schedule', N'shift',
                 '2026-09-26T00:00:00+00:00', '2026-09-26T08:00:00+00:00', N'site', '2026-09-26', '2026-09-26T00:01:00+00:00', 1, 0, 2);
            """;
        command.Parameters.AddWithValue("@ProcessorId", processorId.Value);
        command.Parameters.AddWithValue("@SourceId", $"source-{Guid.NewGuid():N}");
        command.Parameters.AddWithValue("@MachineId", machineId.Value);
        var exception = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(2627, exception.Number);
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task CommitAtomicallyPersistsBothProjectionsAndCheckpoint()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var aggregationStore = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var first = await inputStore.AppendAsync(CreateAppend(machineId, "sql-aggregate-1", 10m, 0), CancellationToken.None);
        var second = await inputStore.AppendAsync(CreateAppend(machineId, "sql-aggregate-2", 20m, 1), CancellationToken.None);
        var processorId = new MetricAggregationProcessorId($"sql-aggregate-{Guid.NewGuid():N}");
        var checkpoint = new MetricAggregationCheckpoint(processorId, first.StreamId, second.Position);
        await aggregationStore.CommitAsync(new MetricAggregationCommit(processorId, null, checkpoint, [first, second]), CancellationToken.None);
        var shift = await aggregationStore.ReadShiftAggregateAsync(processorId, new ShiftMetricAggregateKey(machineId, first.ShiftOccurrenceId, first.Fact.Key), CancellationToken.None);
        var day = await aggregationStore.ReadProductionDayAggregateAsync(processorId, new ProductionDayMetricAggregateKey(machineId, first.ProductionDayId, first.Fact.Key), CancellationToken.None);
        var restored = await aggregationStore.ReadCheckpointAsync(processorId, first.StreamId, CancellationToken.None);
        Assert.NotNull(shift);
        Assert.Equal(30m, shift.Value);
        Assert.Equal(2L, shift.InputCount);
        Assert.Equal(shift, day);
        Assert.Equal(checkpoint, restored);
    }

    [Fact]
    public async Task IdenticalReplayDoesNotInflatePersistedAggregates()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var aggregationStore = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var first = await inputStore.AppendAsync(CreateAppend(machineId, "sql-replay-1", 10m, 10), CancellationToken.None);
        var second = await inputStore.AppendAsync(CreateAppend(machineId, "sql-replay-2", 20m, 11), CancellationToken.None);
        var processorId = new MetricAggregationProcessorId($"sql-replay-{Guid.NewGuid():N}");
        var firstCheckpoint = new MetricAggregationCheckpoint(processorId, first.StreamId, first.Position);
        await aggregationStore.CommitAsync(new MetricAggregationCommit(processorId, null, firstCheckpoint, [first]), CancellationToken.None);
        var secondCheckpoint = new MetricAggregationCheckpoint(processorId, first.StreamId, second.Position);
        await aggregationStore.CommitAsync(new MetricAggregationCommit(processorId, firstCheckpoint, secondCheckpoint, [first, second]), CancellationToken.None);
        var aggregate = await aggregationStore.ReadShiftAggregateAsync(processorId, new ShiftMetricAggregateKey(machineId, first.ShiftOccurrenceId, first.Fact.Key), CancellationToken.None);
        Assert.NotNull(aggregate);
        Assert.Equal(30m, aggregate.Value);
        Assert.Equal(2L, aggregate.InputCount);
    }

    [Fact]
    public async Task StaleCheckpointAndUnseenBehindProgressAreRejectedWithoutMutation()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var aggregationStore = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var first = await inputStore.AppendAsync(CreateAppend(machineId, "sql-progress-1", 10m, 20), CancellationToken.None);
        var second = await inputStore.AppendAsync(CreateAppend(machineId, "sql-progress-2", 20m, 21), CancellationToken.None);
        var third = await inputStore.AppendAsync(CreateAppend(machineId, "sql-progress-3", 30m, 22), CancellationToken.None);
        var processorId = new MetricAggregationProcessorId($"sql-progress-{Guid.NewGuid():N}");
        var acknowledged = new MetricAggregationCheckpoint(processorId, first.StreamId, second.Position);
        await aggregationStore.CommitAsync(new MetricAggregationCommit(processorId, null, acknowledged, []), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await aggregationStore.CommitAsync(new MetricAggregationCommit(processorId, null, new MetricAggregationCheckpoint(processorId, first.StreamId, third.Position), [third]), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await aggregationStore.CommitAsync(new MetricAggregationCommit(processorId, acknowledged, new MetricAggregationCheckpoint(processorId, first.StreamId, third.Position), [first, third]), CancellationToken.None));
        var aggregate = await aggregationStore.ReadShiftAggregateAsync(processorId, new ShiftMetricAggregateKey(machineId, first.ShiftOccurrenceId, first.Fact.Key), CancellationToken.None);
        var restored = await aggregationStore.ReadCheckpointAsync(processorId, first.StreamId, CancellationToken.None);
        Assert.Null(aggregate);
        Assert.Equal(acknowledged, restored);
    }

    [Fact]
    public async Task CommitRejectsPayloadThatDoesNotMatchDurablePositionedFact()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var aggregationStore = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var persisted = await inputStore.AppendAsync(CreateAppend(machineId, "sql-fabricated", 10m, 30), CancellationToken.None);
        var fabricated = new PositionedMetricInputFact(persisted.StreamId, persisted.Position, persisted.Fact with { Value = 999m }, persisted.ShiftOccurrenceId, persisted.ProductionDayId);
        var processorId = new MetricAggregationProcessorId($"sql-fabricated-{Guid.NewGuid():N}");
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await aggregationStore.CommitAsync(new MetricAggregationCommit(processorId, null, new MetricAggregationCheckpoint(processorId, persisted.StreamId, persisted.Position), [fabricated]), CancellationToken.None));
        Assert.Null(await aggregationStore.ReadCheckpointAsync(processorId, persisted.StreamId, CancellationToken.None));
    }

    [Fact]
    public async Task RevisionReaderEnumeratesExactCommittedRevisionsIncludingEmptyMembership()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var store = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var first = await inputStore.AppendAsync(CreateAppend(machineId, "sql-revision-1", 10m, 40), CancellationToken.None);
        var second = await inputStore.AppendAsync(CreateAppend(machineId, "sql-revision-2", 20m, 41), CancellationToken.None);
        var processorId = new MetricAggregationProcessorId($"sql-revision-{Guid.NewGuid():N}");
        var firstRevision = new MetricAggregationCheckpoint(processorId, first.StreamId, first.Position);
        var secondRevision = new MetricAggregationCheckpoint(processorId, first.StreamId, second.Position);
        await store.CommitAsync(new MetricAggregationCommit(processorId, null, firstRevision, []), CancellationToken.None);
        await store.CommitAsync(new MetricAggregationCommit(processorId, firstRevision, secondRevision, [second]), CancellationToken.None);
        var firstChange = await store.ReadNextAsync(processorId, first.StreamId, null, CancellationToken.None);
        var secondChange = await store.ReadNextAsync(processorId, first.StreamId, firstRevision, CancellationToken.None);
        var exactFirst = await store.ReadExactAsync(firstRevision, CancellationToken.None);
        var exactSecond = await store.ReadExactAsync(secondRevision, CancellationToken.None);
        Assert.NotNull(firstChange);
        Assert.Equal(firstRevision, firstChange.Revision);
        Assert.Empty(firstChange.ShiftOccurrenceIds);
        Assert.Empty(firstChange.ProductionDayIds);
        Assert.NotNull(exactFirst);
        Assert.Equal(firstChange.Revision, exactFirst.Revision);
        Assert.Equal(firstChange.ShiftOccurrenceIds, exactFirst.ShiftOccurrenceIds);
        Assert.Equal(firstChange.ProductionDayIds, exactFirst.ProductionDayIds);
        Assert.NotNull(secondChange);
        Assert.Equal(secondRevision, secondChange.Revision);
        Assert.Single(secondChange.ShiftOccurrenceIds);
        Assert.Equal(second.ShiftOccurrenceId, secondChange.ShiftOccurrenceIds[0]);
        Assert.Single(secondChange.ProductionDayIds);
        Assert.Equal(second.ProductionDayId, secondChange.ProductionDayIds[0]);
        Assert.NotNull(exactSecond);
        Assert.Equal(secondChange.Revision, exactSecond.Revision);
        Assert.Equal(secondChange.ShiftOccurrenceIds, exactSecond.ShiftOccurrenceIds);
        Assert.Equal(secondChange.ProductionDayIds, exactSecond.ProductionDayIds);
        Assert.Null(await store.ReadNextAsync(processorId, first.StreamId, secondRevision, CancellationToken.None));
    }

    [Fact]
    public async Task DowntimeFactsRespectHistoricalRevisionAndPlannedMembership()
    {
        var machine = new MachineId(Guid.NewGuid());
        var inputs = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var store = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        async Task<PositionedMetricInputFact> Add(string key, int minute, bool planned)
        {
            var seed = CreateAppend(machine, $"downtime-{Guid.NewGuid():N}", 60m, minute);
            var fact = seed.Fact with { Key = key, IsPlannedProductionTime = planned,
                PlannedProductionScheduleAssignmentId = planned ? new("plan") : null };
            return await inputs.AppendAsync(new DurableMetricInputAppend(seed.StreamId, fact,
                seed.ShiftOccurrenceId, seed.ProductionDayId), CancellationToken.None);
        }
        var first = await Add(MetricInputFactKeys.StoppedDuration, 0, true);
        var excluded = await Add(MetricInputFactKeys.StoppedDuration, 1, false);
        var later = await Add(MetricInputFactKeys.IdleDuration, 2, true);
        var processor = new MetricAggregationProcessorId($"downtime-{Guid.NewGuid():N}");
        var early = new MetricAggregationCheckpoint(processor, first.StreamId, excluded.Position);
        var late = new MetricAggregationCheckpoint(processor, first.StreamId, later.Position);
        await store.CommitAsync(new MetricAggregationCommit(processor, null, early, [first, excluded]), CancellationToken.None);
        await store.CommitAsync(new MetricAggregationCommit(processor, early, late, [later]), CancellationToken.None);
        var historical = await store.ReadShiftDowntimeFactsAsync(early, first.ShiftOccurrenceId, CancellationToken.None);
        Assert.Equal(first, Assert.Single(historical));
        var current = await store.ReadShiftDowntimeFactsAsync(late, first.ShiftOccurrenceId, CancellationToken.None);
        Assert.Equal(2, current.Count);
        Assert.Contains(first, current);
        Assert.Contains(later, current);
        Assert.DoesNotContain(excluded, current);
    }

    [Fact]
    public async Task RevisionedSnapshotUsesExactLedgerRevisionAndHistoricalContributions()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var store = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var first = await inputStore.AppendAsync(CreateAppend(machineId, "sql-historical-1", 10m, 42), CancellationToken.None);
        var second = await inputStore.AppendAsync(CreateAppend(machineId, "sql-historical-2", 20m, 43), CancellationToken.None);
        var processorId = new MetricAggregationProcessorId($"sql-historical-{Guid.NewGuid():N}");
        var firstRevision = new MetricAggregationCheckpoint(processorId, first.StreamId, first.Position);
        var secondRevision = new MetricAggregationCheckpoint(processorId, first.StreamId, second.Position);
        await store.CommitAsync(new MetricAggregationCommit(processorId, null, firstRevision, [first]), CancellationToken.None);
        await store.CommitAsync(new MetricAggregationCommit(processorId, firstRevision, secondRevision, [second]), CancellationToken.None);
        var request = CreateSnapshotRequest(machineId, first, processorId, "historical-proof");
        var firstSnapshot = await store.ReadAtRevisionAsync(request, firstRevision, CancellationToken.None);
        var secondSnapshot = await store.ReadAtRevisionAsync(request, secondRevision, CancellationToken.None);
        Assert.Equal(firstRevision, firstSnapshot.Revision);
        var firstComponent = Assert.Single(firstSnapshot.Components);
        Assert.Equal(10m, firstComponent.Aggregate.Value);
        Assert.Equal(1L, firstComponent.Aggregate.InputCount);
        Assert.Equal(secondRevision, secondSnapshot.Revision);
        var secondComponent = Assert.Single(secondSnapshot.Components);
        Assert.Equal(30m, secondComponent.Aggregate.Value);
        Assert.Equal(2L, secondComponent.Aggregate.InputCount);
    }

    [Fact]
    public async Task RevisionedSnapshotRejectsPositionWithoutCommittedLedgerRevision()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var store = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var first = await inputStore.AppendAsync(CreateAppend(machineId, "sql-ledger-proof-1", 10m, 44), CancellationToken.None);
        var second = await inputStore.AppendAsync(CreateAppend(machineId, "sql-ledger-proof-2", 20m, 45), CancellationToken.None);
        var third = await inputStore.AppendAsync(CreateAppend(machineId, "sql-ledger-proof-3", 30m, 46), CancellationToken.None);
        var processorId = new MetricAggregationProcessorId($"sql-ledger-proof-{Guid.NewGuid():N}");
        var committedRevision = new MetricAggregationCheckpoint(processorId, first.StreamId, third.Position);
        await store.CommitAsync(new MetricAggregationCommit(processorId, null, committedRevision, [first, second, third]), CancellationToken.None);
        var request = CreateSnapshotRequest(machineId, first, processorId, "ledger-proof");
        var neverCommittedRevision = new MetricAggregationCheckpoint(processorId, first.StreamId, second.Position);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.ReadAtRevisionAsync(request, neverCommittedRevision, CancellationToken.None));
        Assert.Equal("Requested historical aggregation revision is not available.", exception.Message);
        var scopedException = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.ReadPeriodScopedSnapshotForQualificationAsync(request, neverCommittedRevision, CancellationToken.None));
        Assert.Equal(exception.Message, scopedException.Message);
    }

    [Fact]
    public async Task RevisionedSnapshotAdvancesAcrossPageWithNoRetainedPeriodFacts()
    {
        var machine = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var store = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var processor = new MetricAggregationProcessorId($"paged-cut-{Guid.NewGuid():N}");
        var inputs = new List<PositionedMetricInputFact>();
        for (var i = 0; i < 2048; i++)
            inputs.Add(await inputStore.AppendAsync(CreateAppend(machine, $"paged-{i}", 1m, 0), CancellationToken.None));
        var seed = CreateAppend(machine, "paged-target", 17m, 0);
        var occurrence = new ShiftOccurrenceId(seed.ShiftOccurrenceId.SiteId,
            seed.ShiftOccurrenceId.ShiftScheduleAssignmentId, seed.ShiftOccurrenceId.ShiftId,
            seed.ShiftOccurrenceId.StartsAtUtc.AddDays(1), seed.ShiftOccurrenceId.EndsAtUtc.AddDays(1));
        var day = new ProductionDayId(seed.ProductionDayId.SiteId, seed.ProductionDayId.BusinessDate.AddDays(1));
        var target = await inputStore.AppendAsync(new DurableMetricInputAppend(seed.StreamId,
            seed.Fact with { StartsAtUtc = seed.Fact.StartsAtUtc.AddDays(1), EndsAtUtc = seed.Fact.EndsAtUtc.AddDays(1) },
            occurrence, day), CancellationToken.None);
        var early = new MetricAggregationCheckpoint(processor, seed.StreamId, inputs[^1].Position);
        await store.CommitAsync(new MetricAggregationCommit(processor, null, early, inputs), CancellationToken.None);
        var late = new MetricAggregationCheckpoint(processor, seed.StreamId, target.Position);
        await store.CommitAsync(new MetricAggregationCommit(processor, early, late, [target]), CancellationToken.None);
        var request = CreateSnapshotRequest(machine, target, processor, "paged-cut");
        Assert.Empty((await store.ReadAtRevisionAsync(request, early, CancellationToken.None)).Components);
        var snapshot = await store.ReadAtRevisionAsync(request, late, CancellationToken.None);
        Assert.Equal(late, snapshot.Revision);
        var component = Assert.Single(snapshot.Components);
        Assert.Equal(17m, component.Aggregate.Value);
        Assert.Equal(1L, component.Aggregate.InputCount);
        var dayRequest = new OperationalMetricComponentSnapshotRequest(
            new OperationalMetricEvaluationKey(machine, new OperationalMetricPeriodId.ProductionDay(day),
                new OperationalMetricDefinitionId("paged-day-cut", "1"), OperationalMetricEvaluationContextKey.Unpartitioned),
            processor, request.Operands);
        foreach (var periodRequest in new[] { request, dayRequest })
        {
            foreach (var cut in new[] { early, late })
            {
                var full = await store.ReadAtRevisionAsync(periodRequest, cut, CancellationToken.None);
                var scoped = await store.ReadPeriodScopedSnapshotForQualificationAsync(periodRequest, cut, CancellationToken.None);
                Assert.Equal(full.Revision, scoped.Revision);
                Assert.Equal(full.Components.Count, scoped.Components.Count);
                if (cut == early)
                    Assert.Empty(scoped.Components);
                else
                    Assert.Equal(Assert.Single(full.Components).Aggregate, Assert.Single(scoped.Components).Aggregate);
            }
        }
    }

    [Fact]
    public async Task PeriodScopedSnapshotMatchesFullCutAcrossMachinesAndRevisions()
    {
        var machine = new MachineId(Guid.NewGuid());
        var otherMachine = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var store = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var first = await inputStore.AppendAsync(CreateAppend(machine, "scope-first", 10m, 0), CancellationToken.None);
        var other = await inputStore.AppendAsync(CreateAppend(otherMachine, "scope-other", 99m, 1), CancellationToken.None);
        var last = await inputStore.AppendAsync(CreateAppend(machine, "scope-last", 20m, 2), CancellationToken.None);
        var processor = new MetricAggregationProcessorId($"scope-isolation-{Guid.NewGuid():N}");
        var early = new MetricAggregationCheckpoint(processor, first.StreamId, first.Position);
        var late = new MetricAggregationCheckpoint(processor, first.StreamId, last.Position);
        var otherProcessor = new MetricAggregationProcessorId($"scope-other-{Guid.NewGuid():N}");
        var otherCut = new MetricAggregationCheckpoint(otherProcessor, other.StreamId, other.Position);
        await store.CommitAsync(new MetricAggregationCommit(processor, null, early, [first]), CancellationToken.None);
        await store.CommitAsync(new MetricAggregationCommit(otherProcessor, null, otherCut, [other]), CancellationToken.None);
        await store.CommitAsync(new MetricAggregationCommit(processor, early, late, [last]), CancellationToken.None);

        foreach (var selected in new[] { machine, otherMachine })
        {
            var selectedProcessor = selected == machine ? processor : otherProcessor;
            var selectedInput = selected == machine ? first : other;
            var shift = CreateSnapshotRequest(selected, selectedInput, selectedProcessor, "scope-shift");
            var day = new OperationalMetricComponentSnapshotRequest(
                new OperationalMetricEvaluationKey(selected, new OperationalMetricPeriodId.ProductionDay(selectedInput.ProductionDayId),
                    new OperationalMetricDefinitionId("scope-day", "1"), OperationalMetricEvaluationContextKey.Unpartitioned),
                selectedProcessor, shift.Operands);
            foreach (var request in new[] { shift, day })
            {
                foreach (var cut in selected == machine ? new[] { early, late } : new[] { otherCut })
                {
                    var full = await store.ReadAtRevisionAsync(request, cut, CancellationToken.None);
                    var scoped = await store.ReadPeriodScopedSnapshotForQualificationAsync(request, cut, CancellationToken.None);
                    Assert.Equal(full.Revision, scoped.Revision);
                    var aggregate = Assert.Single(scoped.Components).Aggregate;
                    Assert.Equal(Assert.Single(full.Components).Aggregate, aggregate);
                    Assert.Equal(selected == otherMachine ? 99m : cut == early ? 10m : 30m, aggregate.Value);
                    Assert.Equal(selected == machine && cut == late ? 2L : 1L, aggregate.InputCount);
                }
            }
        }
    }

    [Fact]
    public async Task PeriodScopedSnapshotDoesNotQualifyExcludedHistoryIntegrity()
    {
        var machine = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var store = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var excluded = await inputStore.AppendAsync(CreateAppend(machine, $"excluded-{Guid.NewGuid():N}", 10m, 0), CancellationToken.None);
        var seed = CreateAppend(machine, $"target-{Guid.NewGuid():N}", 17m, 0);
        var occurrence = new ShiftOccurrenceId(seed.ShiftOccurrenceId.SiteId,
            seed.ShiftOccurrenceId.ShiftScheduleAssignmentId, seed.ShiftOccurrenceId.ShiftId,
            seed.ShiftOccurrenceId.StartsAtUtc.AddDays(1), seed.ShiftOccurrenceId.EndsAtUtc.AddDays(1));
        var day = new ProductionDayId(seed.ProductionDayId.SiteId, seed.ProductionDayId.BusinessDate.AddDays(1));
        var target = await inputStore.AppendAsync(new DurableMetricInputAppend(seed.StreamId,
            seed.Fact with { StartsAtUtc = seed.Fact.StartsAtUtc.AddDays(1), EndsAtUtc = seed.Fact.EndsAtUtc.AddDays(1) },
            occurrence, day), CancellationToken.None);
        var processor = new MetricAggregationProcessorId($"excluded-integrity-{Guid.NewGuid():N}");
        var revision = new MetricAggregationCheckpoint(processor, target.StreamId, target.Position);
        await store.CommitAsync(new MetricAggregationCommit(processor, null, revision, [excluded, target]), CancellationToken.None);
        var shift = CreateSnapshotRequest(machine, target, processor, "excluded-shift");
        var dayRequest = new OperationalMetricComponentSnapshotRequest(
            new OperationalMetricEvaluationKey(machine, new OperationalMetricPeriodId.ProductionDay(day),
                new OperationalMetricDefinitionId("excluded-day", "1"), OperationalMetricEvaluationContextKey.Unpartitioned),
            processor, shift.Operands);
        foreach (var request in new[] { shift, dayRequest })
        {
            var full = await store.ReadAtRevisionAsync(request, revision, CancellationToken.None);
            Assert.Equal(17m, Assert.Single(full.Components).Aggregate.Value);
        }

        // Deliberately damage only the isolated test machine's excluded contribution.
        await using var connection = new SqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE dbo.MetricInputFact SET MetricValue = N'invalid-decimal' WHERE MachineId = @Machine AND FactId = @FactId;";
        command.Parameters.AddWithValue("@Machine", machine.Value);
        command.Parameters.AddWithValue("@FactId", excluded.Fact.Id.Value);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        try
        {
            foreach (var request in new[] { shift, dayRequest })
            {
                await Assert.ThrowsAsync<System.IO.InvalidDataException>(async () =>
                    await store.ReadAtRevisionAsync(request, revision, CancellationToken.None));
                var scoped = await store.ReadPeriodScopedSnapshotForQualificationAsync(request, revision, CancellationToken.None);
                Assert.Equal(17m, Assert.Single(scoped.Components).Aggregate.Value);
            }
        }
        finally
        {
            command.CommandText = "UPDATE dbo.MetricInputFact SET MetricValue = N'10' WHERE MachineId = @Machine AND FactId = @FactId;";
            await command.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task HistoricalReaderReportsSyntheticPeriodReadMeasurements()
    {
        var machine = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var store = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var processor = new MetricAggregationProcessorId($"measure-period-{Guid.NewGuid():N}");
        MetricAggregationCheckpoint? previous = null;
        var seed = CreateAppend(machine, $"measure-{Guid.NewGuid():N}", 17m, 0);
        var target = await inputStore.AppendAsync(seed, CancellationToken.None);
        previous = new MetricAggregationCheckpoint(processor, target.StreamId, target.Position);
        await store.CommitAsync(new MetricAggregationCommit(processor, null, previous, [target]), CancellationToken.None);
        var shift = CreateSnapshotRequest(machine, target, processor, "measure-shift");
        var day = new OperationalMetricComponentSnapshotRequest(
            new OperationalMetricEvaluationKey(machine, new OperationalMetricPeriodId.ProductionDay(target.ProductionDayId),
                new OperationalMetricDefinitionId("measure-day", "1"), OperationalMetricEvaluationContextKey.Unpartitioned),
            processor, shift.Operands);
        foreach (var historyDays in new[] { 0, 10, 50 })
        {
            var priorDays = historyDays == 50 ? 10 : 0;
            var batch = new List<PositionedMetricInputFact>();
            for (var offset = priorDays + 1; offset <= historyDays; offset++)
            {
                var occurrence = new ShiftOccurrenceId(seed.ShiftOccurrenceId.SiteId,
                    seed.ShiftOccurrenceId.ShiftScheduleAssignmentId, seed.ShiftOccurrenceId.ShiftId,
                    seed.ShiftOccurrenceId.StartsAtUtc.AddDays(offset), seed.ShiftOccurrenceId.EndsAtUtc.AddDays(offset));
                var productionDay = new ProductionDayId(seed.ProductionDayId.SiteId, seed.ProductionDayId.BusinessDate.AddDays(offset));
                for (var minute = 0; minute < 10; minute++)
                {
                    var start = seed.Fact.StartsAtUtc.AddDays(offset).AddMinutes(minute);
                    batch.Add(await inputStore.AppendAsync(new DurableMetricInputAppend(seed.StreamId,
                        seed.Fact with { Id = new MetricInputFactId($"measure-{Guid.NewGuid():N}"), StartsAtUtc = start, EndsAtUtc = start.AddMinutes(1) },
                        occurrence, productionDay), CancellationToken.None));
                }
            }
            if (batch.Count > 0)
            {
                var next = new MetricAggregationCheckpoint(processor, target.StreamId, batch[^1].Position);
                await store.CommitAsync(new MetricAggregationCommit(processor, previous, next, batch), CancellationToken.None);
                previous = next;
            }
            foreach (var request in new[] { shift, day })
            foreach (var scoped in new[] { false, true })
            {
                var cut = previous!;
                var expected = await store.ReadAtRevisionAsync(request, cut, CancellationToken.None);
                for (var warmup = 0; warmup < 2; warmup++)
                    _ = scoped
                        ? await store.ReadPeriodScopedSnapshotForQualificationAsync(request, cut, CancellationToken.None)
                        : await store.ReadAtRevisionAsync(request, cut, CancellationToken.None);
                var elapsed = new double[5];
                var allocated = new long[5];
                for (var i = 0; i < elapsed.Length; i++)
                {
                    var before = GC.GetTotalAllocatedBytes(true);
                    var started = System.Diagnostics.Stopwatch.GetTimestamp();
                    var snapshot = scoped
                        ? await store.ReadPeriodScopedSnapshotForQualificationAsync(request, cut, CancellationToken.None)
                        : await store.ReadAtRevisionAsync(request, cut, CancellationToken.None);
                    elapsed[i] = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    allocated[i] = GC.GetTotalAllocatedBytes(true) - before;
                    Assert.Equal(cut, snapshot.Revision);
                    var aggregate = Assert.Single(snapshot.Components).Aggregate;
                    Assert.Equal(Assert.Single(expected.Components).Aggregate, aggregate);
                    Assert.Equal(17m, aggregate.Value);
                    Assert.Equal(1L, aggregate.InputCount);
                }
                Array.Sort(elapsed);
                Array.Sort(allocated);
                _output.WriteLine($"P075 period={request.EvaluationKey.PeriodId.GetType().Name} facts={1 + historyDays * 10} mode={(scoped ? "qualification-only" : "full-cut")} medianMs={elapsed[2]:F3} processAllocatedBytes={allocated[2]}");
            }
        }
    }

    [Fact]
    public async Task RevisionedSnapshotPreservesDistinctOperandsSharingComponent()
    {
        var machine = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var store = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        var input = await inputStore.AppendAsync(CreateAppend(machine, "shared-component", 17m, 0), CancellationToken.None);
        var processor = new MetricAggregationProcessorId($"shared-component-{Guid.NewGuid():N}");
        var revision = new MetricAggregationCheckpoint(processor, input.StreamId, input.Position);
        await store.CommitAsync(new MetricAggregationCommit(processor, null, revision, [input]), CancellationToken.None);
        var original = CreateSnapshotRequest(machine, input, processor, "shared-component");
        var request = new OperationalMetricComponentSnapshotRequest(original.EvaluationKey, processor,
        [
            new OperationalMetricOperandDefinition { OperandName = "first", Source = new OperationalMetricOperandSource.Component(input.Fact.Key), RequiredDimension = MetricDimension.Duration, RequiredUnit = "seconds" },
            new OperationalMetricOperandDefinition { OperandName = "second", Source = new OperationalMetricOperandSource.Component(input.Fact.Key), RequiredDimension = MetricDimension.Duration, RequiredUnit = "seconds" },
            new OperationalMetricOperandDefinition { OperandName = "missing", Source = new OperationalMetricOperandSource.Component("missing-component"), RequiredDimension = MetricDimension.Duration, RequiredUnit = "seconds" }
        ]);
        var snapshot = await store.ReadAtRevisionAsync(request, revision, CancellationToken.None);
        Assert.Equal(revision, snapshot.Revision);
        Assert.Equal(2, snapshot.Components.Count);
        Assert.All(snapshot.Components, component =>
        {
            Assert.Equal(17m, component.Aggregate.Value);
            Assert.Equal(1L, component.Aggregate.InputCount);
        });
    }

    private static OperationalMetricComponentSnapshotRequest CreateSnapshotRequest(MachineId machineId, PositionedMetricInputFact input, MetricAggregationProcessorId processorId, string definitionId) =>
        new(new OperationalMetricEvaluationKey(machineId, new OperationalMetricPeriodId.Shift(input.ShiftOccurrenceId), new OperationalMetricDefinitionId(definitionId, "1"), OperationalMetricEvaluationContextKey.Unpartitioned), processorId,
        [new OperationalMetricOperandDefinition { OperandName = "running", Source = new OperationalMetricOperandSource.Component(input.Fact.Key), RequiredDimension = MetricDimension.Duration, RequiredUnit = "seconds" }]);

    private static DurableMetricInputAppend CreateAppend(MachineId machineId, string factId, decimal value, int minute)
    {
        var siteId = new SiteId("SITE-1");
        var shiftId = new ShiftId("SHIFT-A");
        var scheduleId = new ShiftScheduleAssignmentId("SCHEDULE-A");
        var occurrenceStart = new DateTimeOffset(2026, 8, 27, 6, 0, 0, TimeSpan.Zero);
        var factStart = occurrenceStart.AddMinutes(minute);
        var fact = new DurableMetricInputFact { Id = new MetricInputFactId(factId), Key = "running-duration", Value = value, Unit = "seconds", StartsAtUtc = factStart, EndsAtUtc = factStart.AddMinutes(1), CompanyId = new CompanyId("COMP-1"), SiteId = siteId, ProductionLineId = new ProductionLineId("LINE-1"), MachineId = machineId, ShiftId = shiftId, ShiftScheduleAssignmentId = scheduleId };
        return new DurableMetricInputAppend(MetricInputStreamId.ForMachine(machineId), fact, new ShiftOccurrenceId(siteId, scheduleId, shiftId, occurrenceStart, occurrenceStart.AddHours(8)), new ProductionDayId(siteId, new DateOnly(2026, 8, 27)));
    }
}
