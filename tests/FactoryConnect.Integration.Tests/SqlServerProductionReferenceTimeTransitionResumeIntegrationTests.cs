using FactoryConnect.Abstractions;
using FactoryConnect.Core;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerProductionReferenceTimeTransitionResumeIntegrationTests(
    SqlServerTestDatabaseFixture fixture) : IClassFixture<SqlServerTestDatabaseFixture>
{
    [Fact]
    public async Task ExactCompletedPairExposesNumericReferenceTimeForShiftAndDay()
    {
        var machine = new MachineId(Guid.NewGuid());
        var processor = new MetricAggregationProcessorId($"reference-component-{Guid.NewGuid():N}");
        var standards = new SqlServerProductionStandardAuthority(fixture.ConnectionString);
        var current = await standards.ReadCurrentCutAsync();
        await standards.PublishAsync(new ProductionStandardVersion
        {
            VersionId = $"component-standard-{Guid.NewGuid():N}",
            CompanyId = new CompanyId("COMP-1"),
            SiteId = new SiteId("SITE-1"),
            PartId = new PartId("PART-1"),
            OperationId = new OperationId("OP-1"),
            MachineId = machine,
            SecondsPerUnit = 5m,
            EffectiveFromUtc = new DateTimeOffset(2026, 9, 26, 0, 0, 0, TimeSpan.Zero),
            SourceReference = "approved-component-test",
            PublishedRevision = current.Revision + 1,
        });
        var inputs = new SqlServerMetricInputStore(fixture.ConnectionString);
        var aggregation = new SqlServerMetricAggregationStore(fixture.ConnectionString);
        var first = await inputs.AppendAsync(CreateAppend(machine, "component-a", 1), CancellationToken.None);
        var second = await inputs.AppendAsync(CreateAppend(machine, "component-b", 2), CancellationToken.None);
        var goodFirst = await inputs.AppendAsync(new DurableMetricInputAppend(first.StreamId,
            first.Fact with { Id = new MetricInputFactId($"good-{Guid.NewGuid():N}"),
                Key = MetricInputFactKeys.GoodQuantity, Value = 2 },
            first.ShiftOccurrenceId, first.ProductionDayId), CancellationToken.None);
        var goodSecond = await inputs.AppendAsync(new DurableMetricInputAppend(second.StreamId,
            second.Fact with { Id = new MetricInputFactId($"good-{Guid.NewGuid():N}"),
                Key = MetricInputFactKeys.GoodQuantity, Value = 2 },
            second.ShiftOccurrenceId, second.ProductionDayId), CancellationToken.None);
        var actual = await inputs.AppendAsync(new DurableMetricInputAppend(first.StreamId,
            first.Fact with { Id = new MetricInputFactId($"actual-{Guid.NewGuid():N}"),
                Key = MetricInputFactKeys.RunningDuration, Value = 40m,
                Unit = MetricInputFactUnits.Seconds, SourceQuantityEvidenceId = null },
            first.ShiftOccurrenceId, first.ProductionDayId), CancellationToken.None);
        var planned = await inputs.AppendAsync(new DurableMetricInputAppend(first.StreamId,
            first.Fact with { Id = new MetricInputFactId($"planned-{Guid.NewGuid():N}"),
                Key = MetricInputFactKeys.PlannedProductionDuration, Value = 40m,
                Unit = MetricInputFactUnits.Seconds, SourceQuantityEvidenceId = null },
            first.ShiftOccurrenceId, first.ProductionDayId), CancellationToken.None);
        var revision = new MetricAggregationCheckpoint(processor, first.StreamId, planned.Position);
        await aggregation.CommitAsync(new MetricAggregationCommit(processor, null, revision,
            [first, second, goodFirst, goodSecond, actual, planned]), CancellationToken.None);

        var shift = ReferenceTimeRequest(machine, processor, new OperationalMetricPeriodId.Shift(first.ShiftOccurrenceId));
        var day = ReferenceTimeRequest(machine, processor, new OperationalMetricPeriodId.ProductionDay(first.ProductionDayId));
        Assert.Empty((await aggregation.ReadAtRevisionAsync(shift, revision, CancellationToken.None)).Components);
        var completed = await new SqlServerProductionReferenceTimeConvergenceCoordinator(fixture.ConnectionString)
            .ConvergeAsync(revision, machine, null);
        Assert.True(completed.IsCompleted);
        Assert.Equal(20m, Assert.Single((await aggregation.ReadAtRevisionAsync(shift, revision, CancellationToken.None)).Components).Aggregate.Value);
        Assert.Equal(20m, Assert.Single((await aggregation.ReadAtRevisionAsync(day, revision, CancellationToken.None)).Components).Aggregate.Value);
        Assert.Equal(20m, Assert.Single((await new SqlServerMetricAggregationStore(fixture.ConnectionString)
            .ReadAtRevisionAsync(shift, revision, CancellationToken.None)).Components).Aggregate.Value);

        var catalog = new OperationalMetricDefinitionCatalog(BuiltInOperationalMetricDefinitions.All);
        var projectionProcessor = new OperationalMetricProjectionProcessorId($"reference-projection-{Guid.NewGuid():N}");
        var projectionStore = new SqlServerOperationalMetricProjectionStore(fixture.ConnectionString);
        OperationalMetricProjectionProcessingRuntime CreateRuntime() => new(
            projectionProcessor, processor, first.StreamId,
            new CoherentOperationalMetricEvaluationBatchSource(
                catalog, new SqlServerMetricAggregationStore(fixture.ConnectionString),
                new SqlServerMetricAggregationStore(fixture.ConnectionString),
                processor, first.StreamId, OperationalMetricEvaluationContextKey.Unpartitioned),
            new OperationalMetricProjectionFactory(catalog, projectionProcessor),
            projectionStore,
            new SqlServerOperationalMetricProjectionPrerequisite(fixture.ConnectionString));

        Assert.Equal(10, await CreateRuntime().RunCycleAsync());
        foreach (var period in new OperationalMetricPeriodId[]
                 { new OperationalMetricPeriodId.Shift(first.ShiftOccurrenceId),
                   new OperationalMetricPeriodId.ProductionDay(first.ProductionDayId) })
        {
            var performance = await projectionStore.ReadProjectionAsync(projectionProcessor,
                new OperationalMetricEvaluationKey(machine, period,
                    BuiltInOperationalMetricDefinitions.PerformanceId,
                    OperationalMetricEvaluationContextKey.Unpartitioned), CancellationToken.None);
            var oee = await projectionStore.ReadProjectionAsync(projectionProcessor,
                new OperationalMetricEvaluationKey(machine, period,
                    BuiltInOperationalMetricDefinitions.OeeId,
                    OperationalMetricEvaluationContextKey.Unpartitioned), CancellationToken.None);
            Assert.NotNull(performance);
            Assert.NotNull(oee);
            Assert.Equal(0.5m, performance.Value);
            Assert.Equal(0.5m, oee.Value);
            Assert.Equal(revision, oee.SourceRevision);
        }

        Assert.Equal(0, await CreateRuntime().RunCycleAsync());
    }

    [Fact]
    public async Task QuantityInventoryPreservesExactOccurrenceDayAndHistoricalCut()
    {
        var machine = MachineId.New();
        var processor = new MetricAggregationProcessorId($"quantity-inventory-{Guid.NewGuid():N}");
        var inputs = new SqlServerMetricInputStore(fixture.ConnectionString);
        var aggregation = new SqlServerMetricAggregationStore(fixture.ConnectionString);
        var firstAppend = CreateAppend(machine, "inventory-first", 1);
        var first = await inputs.AppendAsync(firstAppend, CancellationToken.None);

        // Same shift and assignment IDs, but different occurrence bounds and business days.
        DurableMetricInputAppend OtherOccurrence(string name, int hours, int days)
        {
            var append = CreateAppend(machine, name, 1);
            var occurrence = append.ShiftOccurrenceId;
            return new DurableMetricInputAppend(append.StreamId,
                append.Fact with
                {
                    StartsAtUtc = append.Fact.StartsAtUtc.AddHours(hours),
                    EndsAtUtc = append.Fact.EndsAtUtc.AddHours(hours),
                },
                new ShiftOccurrenceId(occurrence.SiteId, occurrence.ShiftScheduleAssignmentId,
                    occurrence.ShiftId, occurrence.StartsAtUtc.AddHours(hours), occurrence.EndsAtUtc.AddHours(hours)),
                new ProductionDayId(append.ProductionDayId.SiteId, append.ProductionDayId.BusinessDate.AddDays(days)));
        }

        var otherShift = await inputs.AppendAsync(OtherOccurrence("inventory-shift", 8, 0), CancellationToken.None);
        var otherDay = await inputs.AppendAsync(OtherOccurrence("inventory-day", 24, 1), CancellationToken.None);
        var a1 = new MetricAggregationCheckpoint(processor, first.StreamId, otherDay.Position);
        await aggregation.CommitAsync(new MetricAggregationCommit(processor, null, a1,
            [first, otherShift, otherDay]), CancellationToken.None);

        var good = await inputs.AppendAsync(new DurableMetricInputAppend(first.StreamId,
            first.Fact with { Id = new MetricInputFactId($"good-{Guid.NewGuid():N}"),
                Key = MetricInputFactKeys.GoodQuantity, Value = 2 },
            first.ShiftOccurrenceId, first.ProductionDayId), CancellationToken.None);
        var a2 = new MetricAggregationCheckpoint(processor, first.StreamId, good.Position);
        await aggregation.CommitAsync(new MetricAggregationCommit(processor, a1, a2, [good]), CancellationToken.None);

        var inventory = new SqlServerProductionQuantitySourceInventoryReader(fixture.ConnectionString);
        var older = Assert.Single((await inventory.ReadAsync(a1, machine, first.ShiftOccurrenceId)).Sources);
        Assert.Equal(first.Fact.SourceQuantityEvidenceId, older.Evidence.Id);
        Assert.Null(older.Evidence.GoodQuantity);
        Assert.Equal(first.Position, Assert.Single(older.ContributingPositions));
        var later = Assert.Single((await inventory.ReadAsync(a2, machine, first.ShiftOccurrenceId)).Sources);
        Assert.Equal(first.Fact.SourceQuantityEvidenceId, later.Evidence.Id);
        Assert.Equal(2, later.Evidence.GoodQuantity);
        Assert.Equal(new[] { first.Position, good.Position }, later.ContributingPositions);
        Assert.Equal(otherShift.Fact.SourceQuantityEvidenceId,
            Assert.Single((await inventory.ReadAsync(a2, machine, otherShift.ShiftOccurrenceId)).Sources).Evidence.Id);
        Assert.Equal(otherDay.Fact.SourceQuantityEvidenceId,
            Assert.Single((await inventory.ReadAsync(a2, machine, otherDay.ShiftOccurrenceId)).Sources).Evidence.Id);

        var day = await aggregation.ReadProductionQuantitySourceCutAsync(a2, machine,
            new OperationalMetricPeriodId.ProductionDay(first.ProductionDayId));
        Assert.Equal(2, day.Sources.Count);
        Assert.Equal(first.Fact.SourceQuantityEvidenceId, day.Sources[0].Evidence.Id);
        Assert.Equal(otherShift.Fact.SourceQuantityEvidenceId, day.Sources[1].Evidence.Id);
        var nextDay = await aggregation.ReadProductionQuantitySourceCutAsync(a2, machine,
            new OperationalMetricPeriodId.ProductionDay(otherDay.ProductionDayId));
        Assert.Equal(otherDay.Fact.SourceQuantityEvidenceId, Assert.Single(nextDay.Sources).Evidence.Id);
    }

    private static OperationalMetricComponentSnapshotRequest ReferenceTimeRequest(
        MachineId machine, MetricAggregationProcessorId processor, OperationalMetricPeriodId period) => new(
        new OperationalMetricEvaluationKey(machine, period,
            BuiltInOperationalMetricDefinitions.PerformanceId,
            OperationalMetricEvaluationContextKey.Unpartitioned),
        processor,
        [new OperationalMetricOperandDefinition
        {
            OperandName = "IdealProductionDuration",
            Source = new OperationalMetricOperandSource.Component(MetricInputKeys.ProductionReferenceTime),
            RequiredDimension = MetricDimension.Duration,
            RequiredUnit = MetricInputFactUnits.Seconds,
        }]);

    [Fact]
    public async Task ConcurrentWorkersConvergeOnOneClaimAndExactSourceSet()
    {
        var machine = new MachineId(Guid.NewGuid());
        var processor = new MetricAggregationProcessorId($"reference-workers-{Guid.NewGuid():N}");
        var inputs = new SqlServerMetricInputStore(fixture.ConnectionString);
        var aggregation = new SqlServerMetricAggregationStore(fixture.ConnectionString);
        var first = await inputs.AppendAsync(CreateAppend(machine, "worker-a", 1), CancellationToken.None);
        var second = await inputs.AppendAsync(CreateAppend(machine, "worker-b", 2), CancellationToken.None);
        var target = new MetricAggregationCheckpoint(processor, first.StreamId, second.Position);
        await aggregation.CommitAsync(new MetricAggregationCommit(processor, null, target, [first, second]), CancellationToken.None);

        var workers = Enumerable.Range(0, 2)
            .Select(_ => new SqlServerProductionReferenceTimeConvergenceCoordinator(fixture.ConnectionString)
                .ConvergeAsync(target, machine, null, CancellationToken.None));
        var transitions = await Task.WhenAll(workers);
        Assert.All(transitions, transition => Assert.True(transition.IsCompleted));
        Assert.Equal(transitions[0], transitions[1]);
        Assert.NotNull(transitions[0].ProductionStandardAuthorityRevision);
        var completedRevision = transitions[0].CompletedReferenceTimeRevision
            ?? throw new InvalidDataException("The completed transition has no reference-time revision.");
        Assert.Equal(2, completedRevision.Value);
        Assert.Equal(2, (await new SqlServerProductionReferenceTimeOutcomeStore(fixture.ConnectionString)
            .ReadAtRevisionAsync(processor, completedRevision, CancellationToken.None)).Count);
        Assert.All(await new SqlServerProductionReferenceTimeOutcomeStore(fixture.ConnectionString)
            .ReadAtRevisionAsync(processor, completedRevision, CancellationToken.None),
            outcome => Assert.Equal(transitions[0].ProductionStandardAuthorityRevision,
                outcome.Resolution.AuthorityRevision));
    }

    [Fact]
    public async Task ProjectionPrerequisiteConvergesExactNextRevisionAndRejectsUnownedReplay()
    {
        var machine = new MachineId(Guid.NewGuid());
        var processor = new MetricAggregationProcessorId($"reference-gate-{Guid.NewGuid():N}");
        var inputs = new SqlServerMetricInputStore(fixture.ConnectionString);
        var aggregation = new SqlServerMetricAggregationStore(fixture.ConnectionString);
        var first = await inputs.AppendAsync(CreateAppend(machine, "gate", 1), CancellationToken.None);
        var a1 = new MetricAggregationCheckpoint(processor, first.StreamId, first.Position);
        await aggregation.CommitAsync(new MetricAggregationCommit(processor, null, a1, [first]), CancellationToken.None);

        var prerequisite = new SqlServerOperationalMetricProjectionPrerequisite(fixture.ConnectionString);
        var replay = new OperationalMetricEvaluationBatchRequest(processor, first.StreamId, a1);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await prerequisite.PrepareAsync(replay, CancellationToken.None);
        });

        var firstRequest = new OperationalMetricEvaluationBatchRequest(processor, first.StreamId, null);
        Assert.Equal(a1, await prerequisite.PrepareAsync(firstRequest, CancellationToken.None));
        Assert.Equal(a1, await prerequisite.PrepareAsync(replay, CancellationToken.None));

        var second = await inputs.AppendAsync(CreateAppend(machine, "gate-next", 2), CancellationToken.None);
        var a2 = new MetricAggregationCheckpoint(processor, first.StreamId, second.Position);
        await aggregation.CommitAsync(new MetricAggregationCommit(processor, a1, a2, [second]), CancellationToken.None);
        Assert.Equal(a2, await prerequisite.PrepareAsync(replay, CancellationToken.None));
        Assert.True((await new SqlServerProductionReferenceTimePublicationTransitionStore(fixture.ConnectionString)
            .ReadAsync(processor, a2.Position, CancellationToken.None))!.IsCompleted);
    }

    [Fact]
    public async Task PartialClaimResumesWithFrozenStartingRevisionAndStandardCut()
    {
        var machine = new MachineId(Guid.NewGuid());
        var processor = new MetricAggregationProcessorId($"reference-resume-{Guid.NewGuid():N}");
        var inputs = new SqlServerMetricInputStore(fixture.ConnectionString);
        var aggregation = new SqlServerMetricAggregationStore(fixture.ConnectionString);
        var first = await inputs.AppendAsync(CreateAppend(machine, "first", 1), CancellationToken.None);
        var second = await inputs.AppendAsync(CreateAppend(machine, "second", 2), CancellationToken.None);
        var third = await inputs.AppendAsync(CreateAppend(machine, "third", 3), CancellationToken.None);
        var a1 = new MetricAggregationCheckpoint(processor, first.StreamId, first.Position);
        var a2 = new MetricAggregationCheckpoint(processor, first.StreamId, third.Position);
        await aggregation.CommitAsync(new MetricAggregationCommit(processor, null, a1, [first]), CancellationToken.None);
        await aggregation.CommitAsync(new MetricAggregationCommit(processor, a1, a2, [second, third]), CancellationToken.None);

        var coordinator = new SqlServerProductionReferenceTimeConvergenceCoordinator(fixture.ConnectionString);
        var completedFirst = await coordinator.ConvergeAsync(a1, machine, null, CancellationToken.None);
        Assert.True(completedFirst.IsCompleted);
        var starting = completedFirst.CompletedReferenceTimeRevision!.Value;
        var frozenStandard = completedFirst.ProductionStandardAuthorityRevision
            ?? throw new InvalidDataException("The first non-empty transition has no standard cut.");

        var transitionStore = new SqlServerProductionReferenceTimePublicationTransitionStore(fixture.ConnectionString);
        var pending = await transitionStore.BeginAsync(
            processor, a2.Position, a1.Position, starting, frozenStandard, CancellationToken.None);
        var standardAuthority = new SqlServerProductionStandardAuthority(fixture.ConnectionString);
        var standardCut = await standardAuthority.ReadCutAsync(frozenStandard, CancellationToken.None);
        var sources = await aggregation.ReadProductionQuantityTransitionSourcesAsync(
            a2, machine, a1.Position, CancellationToken.None);
        Assert.Equal(2, sources.Count);
        var source = sources[0];
        var resolution = ProductionStandardResolver.Resolve(
            source.Evidence, source.ShiftOccurrenceId, source.ProductionDayId, standardCut);
        await new SqlServerProductionReferenceTimeTransitionOutcomeStore(fixture.ConnectionString)
            .AdmitAsync(processor, a2.Position,
                new PublishedProductionReferenceTimeOutcome(
                    new ProductionReferenceTimeAuthorityRevision(starting.Value + 1), resolution),
                CancellationToken.None);

        await standardAuthority.PublishAsync(new ProductionStandardVersion
        {
            VersionId = $"later-standard-{Guid.NewGuid():N}",
            CompanyId = source.Evidence.CompanyId,
            SiteId = source.Evidence.SiteId,
            PartId = source.Evidence.PartId
                ?? throw new InvalidDataException("Produced source has no part selector."),
            OperationId = source.Evidence.OperationId
                ?? throw new InvalidDataException("Produced source has no operation selector."),
            SecondsPerUnit = 5m,
            EffectiveFromUtc = source.Evidence.OccurredAtUtc.AddMinutes(-1),
            SourceReference = "approved-after-claim",
            PublishedRevision = (await standardAuthority.ReadCurrentCutAsync()).Revision + 1,
        }, CancellationToken.None);

        var completed = await new SqlServerProductionReferenceTimeConvergenceCoordinator(fixture.ConnectionString)
            .ConvergeAsync(a2, machine, a1.Position, CancellationToken.None);
        Assert.True(completed.IsCompleted);
        Assert.Equal(pending.StartingReferenceTimeRevision, completed.StartingReferenceTimeRevision);
        Assert.Equal(frozenStandard, completed.ProductionStandardAuthorityRevision);
        var finalRevision = completed.CompletedReferenceTimeRevision
            ?? throw new InvalidDataException("The completed transition has no reference-time revision.");
        Assert.Equal(starting.Value + 2, finalRevision.Value);
        var outcomes = await new SqlServerProductionReferenceTimeOutcomeStore(fixture.ConnectionString)
            .ReadAtRevisionAsync(processor, finalRevision, CancellationToken.None);
        Assert.Equal(3, outcomes.Count);
        Assert.All(outcomes, outcome => Assert.Equal(frozenStandard, outcome.Resolution.AuthorityRevision));
        Assert.Equal(completed, await coordinator.ConvergeAsync(a2, machine, a1.Position, CancellationToken.None));
    }

    private static DurableMetricInputAppend CreateAppend(MachineId machine, string name, int minute)
    {
        var site = new SiteId("SITE-1");
        var shift = new ShiftId("SHIFT-A");
        var schedule = new ShiftScheduleAssignmentId("SCHEDULE-A");
        var start = new DateTimeOffset(2026, 9, 26, 6, 0, 0, TimeSpan.Zero);
        var sourceId = new ProductionQuantityEvidenceId($"{name}-{Guid.NewGuid():N}");
        var fact = new DurableMetricInputFact
        {
            Id = new MetricInputFactId($"fact-{Guid.NewGuid():N}"),
            Key = MetricInputFactKeys.PartCountIncrement,
            Value = 2,
            Unit = MetricInputFactUnits.Count,
            StartsAtUtc = start.AddMinutes(minute),
            EndsAtUtc = start.AddMinutes(minute + 1),
            CompanyId = new CompanyId("COMP-1"),
            SiteId = site,
            MachineId = machine,
            ShiftId = shift,
            ShiftScheduleAssignmentId = schedule,
            PartId = new PartId("PART-1"),
            OperationId = new OperationId("OP-1"),
            SourceQuantityEvidenceId = sourceId,
        };
        return new DurableMetricInputAppend(
            MetricInputStreamId.ForMachine(machine), fact,
            new ShiftOccurrenceId(site, schedule, shift, start, start.AddHours(8)),
            new ProductionDayId(site, new DateOnly(2026, 9, 26)));
    }
}
