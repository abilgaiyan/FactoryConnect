using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class CompletionAuthorityMultipleMachineTests
{
    [Fact]
    public async Task BatchPreservesIndependentMachineAuthority()
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using var connection =
            new SqlConnection(database.ConnectionString);

        await connection.OpenAsync();

        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);

        var start = new DateTimeOffset(
            2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var occurrence = new ShiftOccurrenceId(
            new SiteId("site"),
            new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"),
            start, start.AddHours(8));

        var day = new ProductionDayId(
            occurrence.SiteId, new DateOnly(2026, 1, 1));

        var inputs = new SqlServerMetricInputStore(
            database.ConnectionString);

        var aggregation = new SqlServerMetricAggregationStore(
            database.ConnectionString);

        var writer = new SqlServerSupervisorAuthoritativePublicationWriter(
            database.ConnectionString);

        var convergence =
            new SqlServerProductionReferenceTimeConvergenceCoordinator(
                database.ConnectionString);

        var requests = new List<ShiftCompletionOeeRequest>();

        foreach (var quantities in new[]
        {
            (Good: 10, Rejected: 2, Cycle: 50m),
            (Good: 18, Rejected: 2, Cycle: 30m),
            (Good: 24, Rejected: 6, Cycle: 20m),
        })
        {
            var machineId = Guid.NewGuid();
            var completion = Guid.NewGuid();
            var machine = new MachineId(machineId);
            var total = quantities.Good + quantities.Rejected;

            await using (var setup = new SqlCommand("""
                DECLARE @entry uniqueidentifier = NEWID(),
                        @decision uniqueidentifier = NEWID();

                INSERT dbo.SupervisorProductionEntry
                    (EntryId, MachineId, ShiftScheduleAssignmentId,
                     ShiftId, ShiftStartsAtUtc, ShiftEndsAtUtc,
                     ProductionOrder, PartNumber, Operation,
                     EnteredBy, RecordedAtUtc,
                     GoodQuantity, RejectedQuantity)
                VALUES
                    (@entry, @machine, N'assignment', N'shift',
                     '2026-01-01T00:00:00+00:00',
                     '2026-01-01T08:00:00+00:00',
                     N'WO', N'PART', N'OP', N'operator',
                     '2026-01-01T08:01:00+00:00',
                     @good, @rejected);

                INSERT dbo.SupervisorProductionEntryReview
                    (EntryId, DecisionId, Decision, Reason,
                     ReviewedBy, ReviewedAtUtc)
                VALUES
                    (@entry, @decision, N'Approved', N'Review',
                     N'reviewer', '2026-01-01T08:03:00+00:00');

                INSERT dbo.SupervisorShiftCompletion
                    (CompletionRevisionId, MachineId,
                     ShiftScheduleAssignmentId, ShiftId,
                     ShiftStartsAtUtc, ShiftEndsAtUtc,
                     RevisionNumber, IsCompleted, RecordedBy,
                     RecordedAtUtc, Reason)
                VALUES
                    (@completion, @machine, N'assignment', N'shift',
                     '2026-01-01T00:00:00+00:00',
                     '2026-01-01T08:00:00+00:00',
                     1, 1, N'operator',
                     '2026-01-01T08:04:00+00:00', NULL);

                INSERT dbo.SupervisorCompletionEvidence
                    (CompletionRevisionId, EntryId, EvidenceId,
                     DecisionId, GoodQuantity, RejectedQuantity,
                     IdealCycleSeconds)
                VALUES
                    (@completion, @entry, @entry, @decision,
                     @good, @rejected, @cycle);
                """, connection))
            {
                setup.Parameters.Add("@machine",
                    System.Data.SqlDbType.UniqueIdentifier).Value = machineId;

                setup.Parameters.Add("@completion",
                    System.Data.SqlDbType.UniqueIdentifier).Value = completion;

                setup.Parameters.Add("@good",
                    System.Data.SqlDbType.Int).Value = quantities.Good;

                setup.Parameters.Add("@rejected",
                    System.Data.SqlDbType.Int).Value = quantities.Rejected;

                var cycle = setup.Parameters.Add(
                    "@cycle", System.Data.SqlDbType.Decimal);

                cycle.Precision = 18;
                cycle.Scale = 6;
                cycle.Value = quantities.Cycle;

                await setup.ExecuteNonQueryAsync();
            }

            Assert.True(await writer.PublishAsync(completion));

            var stream = MetricInputStreamId.ForMachine(machine);

            var processor = new MetricAggregationProcessorId(
                $"multi-machine-{Guid.NewGuid():N}");

            var fact = new DurableMetricInputFact
            {
                Id = new MetricInputFactId(Guid.NewGuid().ToString("D")),
                Key = MetricInputFactKeys.PartCountIncrement,
                Value = total,
                Unit = MetricInputFactUnits.Count,
                StartsAtUtc = occurrence.EndsAtUtc.AddTicks(-1),
                EndsAtUtc = occurrence.EndsAtUtc,
                CompanyId = new CompanyId("company"),
                SiteId = occurrence.SiteId,
                MachineId = machine,
                ShiftId = occurrence.ShiftId,
                ShiftScheduleAssignmentId =
                    occurrence.ShiftScheduleAssignmentId,
                ProductionOrderId = new ProductionOrderId("WO"),
                PartId = new PartId("PART"),
                OperationId = new OperationId("OP"),
                SourceQuantityEvidenceId = new ProductionQuantityEvidenceId(
                    $"supervisor-publication:{completion:D}"),
            };

            var produced = await inputs.AppendAsync(
                new DurableMetricInputAppend(stream, fact, occurrence, day),
                CancellationToken.None);

            var good = await inputs.AppendAsync(
                new DurableMetricInputAppend(stream, fact with
                {
                    Id = new MetricInputFactId(Guid.NewGuid().ToString("D")),
                    Key = MetricInputFactKeys.GoodQuantity,
                    Value = quantities.Good,
                }, occurrence, day), CancellationToken.None);

            var rejected = await inputs.AppendAsync(
                new DurableMetricInputAppend(stream, fact with
                {
                    Id = new MetricInputFactId(Guid.NewGuid().ToString("D")),
                    Key = MetricInputFactKeys.RejectedQuantity,
                    Value = quantities.Rejected,
                }, occurrence, day), CancellationToken.None);

            var checkpoint = new MetricAggregationCheckpoint(
                processor, stream, rejected.Position);

            await aggregation.CommitAsync(
                new MetricAggregationCommit(processor, null, checkpoint,
                    [produced, good, rejected]), CancellationToken.None);

            var completed = await convergence.ConvergeAsync(
                checkpoint, machine, null);

            Assert.True(completed.IsCompleted);

            var report = new ProductionDayShiftOperationalMetricReport(
                new OperationalMetricReportingSource(machine,
                    new OperationalMetricProjectionProcessorId(
                        $"projection-{machineId:N}")),
                day, new ProductionLineId("line"), occurrence,
                OperationalMetricEvaluationContextKey.Unpartitioned,
                checkpoint, []);

            var operands = new AggregateOeeOperands(
                800, 1000, total * quantities.Cycle,
                quantities.Good, total);

            requests.Add(new ShiftCompletionOeeRequest(report, operands));
        }

        var qualifier = new SqlServerShiftCompletionOeeQualifier(
            database.ConnectionString);

        var valid = await qualifier.ReadBlockersAsync(
            requests, CancellationToken.None);

        Assert.Equal(3, valid.Count);

        Assert.All(valid, blocker =>
            Assert.Equal(ShiftCompletionOeeBlocker.None, blocker));

        foreach (var request in requests)
        {
            Assert.Equal(ShiftCompletionOeeBlocker.None,
                await qualifier.ReadBlockerAsync(
                    request.Report, request.Operands,
                    CancellationToken.None));
        }

        foreach (var repetitions in new[] { 1, 10, 25 })
        {
            var population = Enumerable.Range(0, repetitions)
                .SelectMany(_ => requests)
                .ToArray();

            using var singleCounter = new CompletionAuthoritySqlCounter(
                database.ConnectionString);

            using var batchCounter = new CompletionAuthoritySqlCounter(
                database.ConnectionString);

            var singleQualifier = new SqlServerShiftCompletionOeeQualifier(
                singleCounter.ConnectionString);

            var batchQualifier = new SqlServerShiftCompletionOeeQualifier(
                batchCounter.ConnectionString);

            var expectedBlockers =
                new ShiftCompletionOeeBlocker[population.Length];

            var singleTimer = System.Diagnostics.Stopwatch.StartNew();

            for (var i = 0; i < population.Length; i++)
            {
                expectedBlockers[i] =
                    await singleQualifier.ReadBlockerAsync(
                        population[i].Report,
                        population[i].Operands,
                        CancellationToken.None);
            }

            singleTimer.Stop();

            var batchTimer = System.Diagnostics.Stopwatch.StartNew();

            var actualBlockers =
                await batchQualifier.ReadBlockersAsync(
                    population, CancellationToken.None);

            batchTimer.Stop();

            Assert.Equal(expectedBlockers, actualBlockers.ToArray());

            Assert.All(actualBlockers, blocker =>
                Assert.Equal(ShiftCompletionOeeBlocker.None, blocker));

            var singleCommands = singleCounter.Executions;
            var batchCommands = batchCounter.Executions;

            Assert.NotEmpty(singleCommands);
            Assert.NotEmpty(batchCommands);

            Assert.All(singleCommands, execution =>
                Assert.False(execution.Failed));

            Assert.All(batchCommands, execution =>
                Assert.False(execution.Failed));

            Assert.Equal(0, singleCounter.PendingCount);
            Assert.Equal(0, batchCounter.PendingCount);

            Assert.Null(singleCounter.ListenerError);
            Assert.Null(batchCounter.ListenerError);

            Assert.True(batchCommands.Length < singleCommands.Length);

            var reduction = 100d *
                (singleCommands.Length - batchCommands.Length) /
                singleCommands.Length;

            Console.WriteLine(
                $"Multiple-machine SQL benchmark: " +
                $"Machines={requests.Count} " +
                $"Requests={population.Length} " +
                $"SingleCommands={singleCommands.Length} " +
                $"BatchCommands={batchCommands.Length} " +
                $"Reduction={reduction:F2}% " +
                $"SingleSqlMs={singleCommands.Sum(x => x.ElapsedMilliseconds):F3} " +
                $"BatchSqlMs={batchCommands.Sum(x => x.ElapsedMilliseconds):F3} " +
                $"SingleWallMs={singleTimer.Elapsed.TotalMilliseconds:F3} " +
                $"BatchWallMs={batchTimer.Elapsed.TotalMilliseconds:F3}");
        }

// Correct machine authority with another machine's quantities.
        var wrongQuantity = new ShiftCompletionOeeRequest(
            requests[0].Report, requests[1].Operands);

        var original = requests[0].Report;

        // Missing revision must not affect other requests.
        var missing = new ShiftCompletionOeeRequest(
            new ProductionDayShiftOperationalMetricReport(
                original.Source, original.ProductionDayId,
                original.ProductionLineId, original.ShiftOccurrenceId,
                original.ContextKey, null, []),
            requests[0].Operands);

        // Machine identity and aggregation authority deliberately disagree.
        var identityError = Assert.Throws<ArgumentException>(() =>
            new ProductionDayShiftOperationalMetricReport(
                requests[1].Report.Source,
                original.ProductionDayId,
                original.ProductionLineId,
                original.ShiftOccurrenceId,
                original.ContextKey,
                original.SourceRevision, []));

        Assert.Equal("sourceRevision", identityError.ParamName);

        ShiftCompletionOeeRequest[] mixed =
        [
            requests[2], wrongQuantity, requests[0],
            missing, requests[1], requests[2],
        ];

        ShiftCompletionOeeBlocker[] expected =
        [
            ShiftCompletionOeeBlocker.None,
            ShiftCompletionOeeBlocker.CompletionQuantityMismatch,
            ShiftCompletionOeeBlocker.None,
            ShiftCompletionOeeBlocker.CompletionProofUnavailable,
            ShiftCompletionOeeBlocker.None,
            ShiftCompletionOeeBlocker.None,
        ];

        var actual = await qualifier.ReadBlockersAsync(
            mixed, CancellationToken.None);

        Assert.Equal(expected, actual.ToArray());

        for (var i = 0; i < mixed.Length; i++)
        {
            Assert.Equal(expected[i],
                await qualifier.ReadBlockerAsync(
                    mixed[i].Report, mixed[i].Operands,
                    CancellationToken.None));
        }
    }
}
