using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Persistence.SqlServer;
using Xunit;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerProductionDayShiftOperationalMetricConformanceIntegrationTests :
    IClassFixture<SqlServerTestDatabaseFixture>
{
    private readonly SqlServerTestDatabaseFixture _fixture;

    public SqlServerProductionDayShiftOperationalMetricConformanceIntegrationTests(
        SqlServerTestDatabaseFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task RosterOwnedShiftExposesItsPublishedOperationalMetrics()
    {
        var scenario = await CreateScenarioAsync();
        var page = await ReadPageAsync(scenario);

        var item = Assert.Single(page.Items);
        Assert.Null(page.ContinuationToken);
        Assert.Equal(scenario.Source.MachineId, item.Source.MachineId);
        Assert.Equal(scenario.ProcessorId, item.Source.ProcessorId);
        Assert.Equal(scenario.ProductionDayId, item.ProductionDayId);
        Assert.Equal(scenario.LineId, item.ProductionLineId);
        Assert.Equal(scenario.RosteredOccurrence, item.ShiftOccurrenceId);
        Assert.Equal(scenario.Context, item.ContextKey);
        Assert.NotNull(item.SourceRevision);
        Assert.Equal(scenario.Source.Checkpoint, item.SourceRevision);

        var metric = Assert.Single(item.Metrics);
        Assert.Equal(
            new OperationalMetricDefinitionId("availability", "1"),
            metric.DefinitionId);
        Assert.Equal(OperationalMetricEvaluationStatus.Calculated, metric.Status);
        Assert.Equal(0.8m, metric.Value);
    }

    [Fact]
    public async Task OffRosterPublishedShiftDoesNotLeakIntoProductionDayShiftReporting()
    {
        var scenario = await CreateScenarioAsync();
        var page = await ReadPageAsync(scenario);

        var item = Assert.Single(page.Items);
        Assert.Equal(scenario.RosteredOccurrence, item.ShiftOccurrenceId);
        Assert.DoesNotContain(
            page.Items,
            report => report.ShiftOccurrenceId == scenario.OffRosterOccurrence);
    }

    [Fact]
    public async Task PublishedZeroProductionShiftContributesDurationsWithoutInventingItsOwnOee()
    {
        var source = await CreateSourceAsync();
        var processor = new OperationalMetricProjectionProcessorId($"zero-production-{Guid.NewGuid():N}");
        var site = new SiteId("SITE-1");
        var line = new ProductionLineId("LINE-1");
        var start = new DateTimeOffset(2026, 9, 7, 6, 0, 0, TimeSpan.Zero);
        var day = new ProductionDayId(site, new DateOnly(2026, 9, 7));
        var first = new ShiftOccurrenceId(site, new ShiftScheduleAssignmentId("SCHEDULE-A"),
            new ShiftId("SHIFT-A"), start, start.AddHours(8));
        var second = new ShiftOccurrenceId(site, new ShiftScheduleAssignmentId("SCHEDULE-B"),
            new ShiftId("SHIFT-B"), first.EndsAtUtc, first.EndsAtUtc.AddHours(8));
        var context = OperationalMetricEvaluationContextKey.Unpartitioned;

        OperationalMetricProjection[] Build(ShiftOccurrenceId shift, bool zero)
        {
            var period = new OperationalMetricPeriodId.Shift(shift);
            var revision = source.Checkpoint;
            OperationalMetricComponentProjectionEvidence Operand(string name, string key, decimal value, bool quantity = false) =>
                new(name, new OperationalMetricAggregateSourceIdentity(revision.ProcessorId, source.MachineId, period, key),
                    revision, quantity ? MetricDimension.Quantity : MetricDimension.Duration, value,
                    quantity ? MetricInputFactUnits.Count : MetricInputFactUnits.Seconds, 1,
                    shift.StartsAtUtc, shift.StartsAtUtc);
            OperationalMetricProjection Ratio(OperationalMetricDefinitionId id, decimal? value, string? denominator,
                params OperationalMetricComponentProjectionEvidence[] operands) =>
                new(processor, new OperationalMetricEvaluationKey(source.MachineId, period, id, context),
                    value is null ? OperationalMetricEvaluationStatus.Unavailable : OperationalMetricEvaluationStatus.Calculated,
                    value, OperationalMetricUnits.Ratio,
                    value is null ? OperationalMetricEvaluationReasonCode.ZeroDenominator : null,
                    denominator, revision, operands);

            var availability = Ratio(BuiltInOperationalMetricDefinitions.AvailabilityId, zero ? 0m : 0.8m, null,
                Operand("ActualProductionTime", MetricInputKeys.ActualProductionTime, zero ? 0 : 80),
                Operand("PlannedOperatingTime", MetricInputKeys.PlannedOperatingTime, 100));
            var performance = Ratio(BuiltInOperationalMetricDefinitions.PerformanceId, zero ? null : 0.75m,
                zero ? "ActualProductionTime" : null,
                Operand("ActualProductionTime", MetricInputKeys.ActualProductionTime, zero ? 0 : 80),
                Operand("IdealProductionDuration", MetricInputKeys.ProductionReferenceTime, zero ? 0 : 60));
            var quality = Ratio(BuiltInOperationalMetricDefinitions.QualityId, zero ? null : 0.9m,
                zero ? "TotalQuantity" : null,
                Operand("GoodQuantity", MetricInputKeys.GoodQuantity, zero ? 0 : 9, true),
                Operand("TotalQuantity", MetricInputKeys.ProducedQuantity, zero ? 0 : 10, true));
            var oee = new OperationalMetricProjection(processor,
                new OperationalMetricEvaluationKey(source.MachineId, period, BuiltInOperationalMetricDefinitions.OeeId, context),
                zero ? OperationalMetricEvaluationStatus.Unavailable : OperationalMetricEvaluationStatus.Calculated,
                zero ? null : 0.54m, OperationalMetricUnits.Ratio,
                zero ? OperationalMetricEvaluationReasonCode.DependencyUnavailable : null,
                zero ? "Performance" : null, revision, dependencyEvidence:
                [
                    new("Availability", availability.Key.DefinitionId, availability),
                    new("Performance", performance.Key.DefinitionId, performance),
                    new("Quality", quality.Key.DefinitionId, quality)
                ]);
            return [availability, performance, quality, oee];
        }

        OperationalMetricProjection[] projections = [..Build(first, false), ..Build(second, true)];
        await PublishAsync(new OperationalMetricProjectionCommit(processor, null,
            new OperationalMetricProjectionCheckpoint(processor, source.Checkpoint,
                new OperationalMetricProjectionBatchManifest(projections.Select(p => p.Key))), projections));
        var rosterStore = new SqlServerMachineShiftOccurrenceRosterStore(_fixture.ConnectionString);
        await rosterStore.CommitAsync(new MachineShiftOccurrenceRosterCommit(null,
            new MachineShiftOccurrenceRoster(source.MachineId, line, day, new MachineShiftOccurrenceRosterRevision(1),
                [new(source.MachineId, line, first, day), new(source.MachineId, line, second, day)])),
            CancellationToken.None);
        var metricReader = new OperationalMetricReportReader(new SqlServerOperationalMetricProjectionQueryReader(_fixture.ConnectionString));
        var evidence = new AggregateOeeEvidenceReader(metricReader);
        var secondReport = await metricReader.ReadShiftAsync(processor, source.MachineId, second, context, CancellationToken.None);
        Assert.NotNull(secondReport);
        var zeroOee = Assert.Single(secondReport.Metrics, item => item.DefinitionId == BuiltInOperationalMetricDefinitions.OeeId);
        Assert.Equal(OperationalMetricEvaluationStatus.Unavailable, zeroOee.Status);
        Assert.Null(zeroOee.Value);
        Assert.Equal(new AggregateOeeOperands(0, 100, 0, 0, 0), await evidence.ReadAsync(secondReport, CancellationToken.None));
        var reader = new ProductionLineOeeReader(new ProductionDayShiftOperationalMetricReader(rosterStore, metricReader), evidence);
        var query = new ProductionDayShiftOperationalMetricQuery(
            [new(new OperationalMetricReportingSource(source.MachineId, processor), day)], context);
        var report = Assert.Single(await reader.ReadHistoricalMachinesAsync(query, CancellationToken.None));
        Assert.Equal(2, report.ExpectedOccurrences);
        Assert.Equal(2, report.QualifiedOccurrences);
        Assert.Equal(0.4m, report.Metrics.Availability);
        Assert.Equal(0.75m, report.Metrics.Performance);
        Assert.Equal(0.9m, report.Metrics.Quality);
        Assert.Equal(0.27m, report.Metrics.Oee);

        // The following day is authoritatively unscheduled, not a missing roster.
        var nextDay = new ProductionDayId(site, day.BusinessDate.AddDays(1));
        await rosterStore.CommitAsync(new MachineShiftOccurrenceRosterCommit(null,
            new MachineShiftOccurrenceRoster(source.MachineId, line, nextDay,
                new MachineShiftOccurrenceRosterRevision(1), [])), CancellationToken.None);
        var unscheduledQuery = new ProductionDayShiftOperationalMetricQuery(
            [new(new OperationalMetricReportingSource(source.MachineId, processor), nextDay)], context);
        var unscheduled = Assert.Single(await reader.ReadHistoricalMachinesAsync(unscheduledQuery, CancellationToken.None));
        Assert.Equal(nextDay.BusinessDate, unscheduled.From);
        Assert.Equal(0, unscheduled.ExpectedOccurrences);
        Assert.Equal(0, unscheduled.QualifiedOccurrences);
        Assert.Equal(new AggregateOeeResult(null, null, null, null), unscheduled.Metrics);

        var rangeQuery = new ProductionDayShiftOperationalMetricQuery(
            [..query.Sources, ..unscheduledQuery.Sources], context);
        var range = Assert.Single(await reader.ReadHistoricalMachinesAsync(rangeQuery, CancellationToken.None));
        Assert.Equal(day.BusinessDate, range.From);
        Assert.Equal(nextDay.BusinessDate, range.Through);
        Assert.Equal(2, range.ExpectedOccurrences);
        Assert.Equal(2, range.QualifiedOccurrences);
        Assert.Equal(0.27m, range.Metrics.Oee);
        var missingDay = new ProductionDayId(site, nextDay.BusinessDate.AddDays(1));
        var missingQuery = new ProductionDayShiftOperationalMetricQuery(
            [..rangeQuery.Sources, new(new OperationalMetricReportingSource(source.MachineId, processor), missingDay)], context);
        await Assert.ThrowsAsync<ProductionDayShiftRosterCoverageRequiredException>(() =>
            reader.ReadHistoricalMachinesAsync(missingQuery, CancellationToken.None).AsTask());
    }

    private async Task<ScenarioFixture> CreateScenarioAsync()
    {
        var source = await CreateSourceAsync();
        var processorId = new OperationalMetricProjectionProcessorId(
            $"production-day-shift-{Guid.NewGuid():N}");
        var siteId = new SiteId("SITE-1");
        var lineId = new ProductionLineId("LINE-1");
        var productionDayId = new ProductionDayId(siteId, new DateOnly(2026, 9, 7));
        var rosteredOccurrence = new ShiftOccurrenceId(
            siteId,
            new ShiftScheduleAssignmentId("SCHEDULE-A"),
            new ShiftId("SHIFT-A"),
            new DateTimeOffset(2026, 9, 7, 6, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 9, 7, 14, 0, 0, TimeSpan.Zero));
        var offRosterOccurrence = new ShiftOccurrenceId(
            siteId,
            new ShiftScheduleAssignmentId("SCHEDULE-B"),
            new ShiftId("SHIFT-B"),
            new DateTimeOffset(2026, 9, 7, 14, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 9, 7, 22, 0, 0, TimeSpan.Zero));
        var context = OperationalMetricEvaluationContextKey.Unpartitioned;

        var rosteredProjection = CreateCalculated(
            processorId,
            new OperationalMetricEvaluationKey(
                source.MachineId,
                new OperationalMetricPeriodId.Shift(rosteredOccurrence),
                new OperationalMetricDefinitionId("availability", "1"),
                context),
            source.Checkpoint,
            0.8m);
        var offRosterProjection = CreateCalculated(
            processorId,
            new OperationalMetricEvaluationKey(
                source.MachineId,
                new OperationalMetricPeriodId.Shift(offRosterOccurrence),
                new OperationalMetricDefinitionId("availability", "1"),
                context),
            source.Checkpoint,
            0.6m);

        await PublishAsync(
            new OperationalMetricProjectionCommit(
                processorId,
                null,
                new OperationalMetricProjectionCheckpoint(
                    processorId,
                    source.Checkpoint,
                    new OperationalMetricProjectionBatchManifest(
                        [rosteredProjection.Key, offRosterProjection.Key])),
                [rosteredProjection, offRosterProjection]));

        var rosterStore = new SqlServerMachineShiftOccurrenceRosterStore(_fixture.ConnectionString);
        await rosterStore.CommitAsync(
            new MachineShiftOccurrenceRosterCommit(
                null,
                new MachineShiftOccurrenceRoster(
                    source.MachineId,
                    lineId,
                    productionDayId,
                    new MachineShiftOccurrenceRosterRevision(1),
                    [
                        new MachineShiftOccurrenceOwnership(
                            source.MachineId,
                            lineId,
                            rosteredOccurrence,
                            productionDayId),
                    ])),
            CancellationToken.None);

        IOperationalMetricProjectionQueryReader projectionReader =
            new SqlServerOperationalMetricProjectionQueryReader(_fixture.ConnectionString);
        IOperationalMetricReportReader metricReader =
            new OperationalMetricReportReader(projectionReader);
        IProductionDayShiftOperationalMetricReader productionDayReader =
            new ProductionDayShiftOperationalMetricReader(rosterStore, metricReader);
        var pagingReader = new ProductionDayShiftOperationalMetricQueryReader(productionDayReader);

        return new ScenarioFixture(
            source,
            processorId,
            lineId,
            productionDayId,
            rosteredOccurrence,
            offRosterOccurrence,
            context,
            pagingReader);
    }

    private static async Task<ReportingPage<ProductionDayShiftOperationalMetricReport>> ReadPageAsync(
        ScenarioFixture scenario)
    {
        var reportingSource = new OperationalMetricReportingSource(
            scenario.Source.MachineId,
            scenario.ProcessorId);
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [new ProductionDayShiftReportingSource(reportingSource, scenario.ProductionDayId)],
            scenario.Context);

        return await scenario.PagingReader.ReadAsync(
            new ProductionDayShiftOperationalMetricPageQuery(
                selection,
                new ReportingPageRequest(10)),
            CancellationToken.None);
    }

    private async Task PublishAsync(OperationalMetricProjectionCommit commit)
    {
        var transaction = new SqlServerOperationalMetricProjectionCommitTransaction(
            _fixture.ConnectionString);
        await transaction.ExecuteAsync(
            commit,
            async (context, cancellationToken) =>
                await SqlServerOperationalMetricProjectionPublication.ExecuteAsync(
                    context,
                    commit,
                    cancellationToken),
            CancellationToken.None);
    }

    private async Task<SourceFixture> CreateSourceAsync()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var inputStore = new SqlServerMetricInputStore(_fixture.ConnectionString);
        var fact = await inputStore.AppendAsync(
            CreateAppend(machineId, $"production-day-shift-source-{Guid.NewGuid():N}"),
            CancellationToken.None);
        var aggregationProcessorId = new MetricAggregationProcessorId(
            $"production-day-shift-aggregation-{Guid.NewGuid():N}");
        var checkpoint = new MetricAggregationCheckpoint(
            aggregationProcessorId,
            fact.StreamId,
            fact.Position);
        var aggregationStore = new SqlServerMetricAggregationStore(_fixture.ConnectionString);
        await aggregationStore.CommitAsync(
            new MetricAggregationCommit(aggregationProcessorId, null, checkpoint, []),
            CancellationToken.None);
        return new SourceFixture(machineId, checkpoint);
    }

    private static DurableMetricInputAppend CreateAppend(MachineId machineId, string factId)
    {
        var siteId = new SiteId("SITE-1");
        var shiftId = new ShiftId("SHIFT-A");
        var scheduleId = new ShiftScheduleAssignmentId("SCHEDULE-A");
        var start = new DateTimeOffset(2026, 9, 7, 6, 0, 0, TimeSpan.Zero);
        var fact = new DurableMetricInputFact
        {
            Id = new MetricInputFactId(factId),
            Key = "running-duration",
            Value = 1m,
            Unit = "seconds",
            StartsAtUtc = start,
            EndsAtUtc = start.AddMinutes(1),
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
            new ShiftOccurrenceId(siteId, scheduleId, shiftId, start, start.AddHours(8)),
            new ProductionDayId(siteId, DateOnly.FromDateTime(start.UtcDateTime)));
    }

    private static OperationalMetricProjection CreateCalculated(
        OperationalMetricProjectionProcessorId processorId,
        OperationalMetricEvaluationKey key,
        MetricAggregationCheckpoint revision,
        decimal value) =>
        new(
            processorId,
            key,
            OperationalMetricEvaluationStatus.Calculated,
            value,
            "ratio",
            null,
            null,
            revision);

    private sealed record ScenarioFixture(
        SourceFixture Source,
        OperationalMetricProjectionProcessorId ProcessorId,
        ProductionLineId LineId,
        ProductionDayId ProductionDayId,
        ShiftOccurrenceId RosteredOccurrence,
        ShiftOccurrenceId OffRosterOccurrence,
        OperationalMetricEvaluationContextKey Context,
        ProductionDayShiftOperationalMetricQueryReader PagingReader);

    private sealed record SourceFixture(
        MachineId MachineId,
        MetricAggregationCheckpoint Checkpoint);
}
