using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class OperationalMetricReportReaderTests
{
    [Fact]
    public async Task MultiShiftUsesOneBatchAndPreservesHistoricalRevisionsAndMissingReports()
    {
        var fixture = CreateFixture();
        var first = Shift(fixture.SiteId);
        var second = new ShiftOccurrenceId(first.SiteId, first.ShiftScheduleAssignmentId,
            new ShiftId("shift-b"), first.EndsAtUtc, first.EndsAtUtc.AddHours(8));
        var third = new ShiftOccurrenceId(first.SiteId, first.ShiftScheduleAssignmentId,
            new ShiftId("shift-c"), second.EndsAtUtc, second.EndsAtUtc.AddHours(8));
        var later = new MetricAggregationCheckpoint(fixture.Revision.ProcessorId,
            fixture.Revision.StreamId, new MetricInputPosition(20));
        var summaries = new[]
        {
            new OperationalMetricProjectionSummary(Projection(fixture, new OperationalMetricPeriodId.Shift(first),
                BuiltInOperationalMetricDefinitions.UtilizationId, 0.17m)),
            new OperationalMetricProjectionSummary(Projection(fixture, new OperationalMetricPeriodId.Shift(second),
                BuiltInOperationalMetricDefinitions.PerformanceId, OperationalMetricEvaluationStatus.InsufficientEvidence,
                null, OperationalMetricEvaluationReasonCode.MissingReferenceTime, "IdealProductionDuration", later)),
        };
        var provider = new BatchOnlyQueryReader(summaries);
        var reader = new OperationalMetricReportReader(provider);
        var reports = await reader.ReadShiftsAsync(fixture.ProjectionProcessorId, fixture.MachineId,
            [first, second, third], OperationalMetricEvaluationContextKey.Unpartitioned, default);
        Assert.Equal(1, provider.BatchCount);
        Assert.Equal(3, reports.Count);
        Assert.Equal(fixture.Revision, reports[0]!.SourceRevision);
        Assert.Equal(later, reports[1]!.SourceRevision);
        Assert.Equal(0.17m, Assert.Single(reports[0]!.Metrics).Value);
        Assert.Equal(OperationalMetricEvaluationReasonCode.MissingReferenceTime,
            Assert.Single(reports[1]!.Metrics).ReasonCode);
        Assert.Null(reports[2]);
    }

    [Fact]
    public async Task MultiShiftRejectsForeignAuthorityAndDuplicateDefinitions()
    {
        var fixture = CreateFixture();
        var shift = Shift(fixture.SiteId);
        var summary = new OperationalMetricProjectionSummary(Projection(fixture,
            new OperationalMetricPeriodId.Shift(shift), BuiltInOperationalMetricDefinitions.UtilizationId, 0.17m));
        var reader = new OperationalMetricReportReader(new BatchOnlyQueryReader([summary, summary]));
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadShiftsAsync(
            fixture.ProjectionProcessorId, fixture.MachineId, [shift],
            OperationalMetricEvaluationContextKey.Unpartitioned, default).AsTask());
        reader = new OperationalMetricReportReader(new BatchOnlyQueryReader([summary]));
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadShiftsAsync(
            new OperationalMetricProjectionProcessorId("other-source"), fixture.MachineId, [shift],
            OperationalMetricEvaluationContextKey.Unpartitioned, default).AsTask());
    }

    [Fact]
    public async Task MultiShiftCancellationDoesNotReturnPartialResults()
    {
        var fixture = CreateFixture();
        using var cancellation = new CancellationTokenSource();
        var provider = new BatchOnlyQueryReader([], cancellation);
        var reader = new OperationalMetricReportReader(provider);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadShiftsAsync(
            fixture.ProjectionProcessorId, fixture.MachineId, [Shift(fixture.SiteId)],
            OperationalMetricEvaluationContextKey.Unpartitioned, cancellation.Token).AsTask());
        Assert.Equal(1, provider.BatchCount);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    public async Task BatchDetailsUseOneCallAndRejectInvalidIdentities(string scenario)
    {
        var fixture = CreateFixture();
        var period = new OperationalMetricPeriodId.Shift(Shift(fixture.SiteId));
        var availability = Projection(fixture, period, BuiltInOperationalMetricDefinitions.AvailabilityId, 0.75m);
        var quality = Projection(fixture, period, BuiltInOperationalMetricDefinitions.QualityId, 0.9m);
        var provider = new BatchDetailReader(scenario switch
        {
            "duplicate" => [availability, availability],
            "foreign" => [quality, Projection(fixture, period, BuiltInOperationalMetricDefinitions.UtilizationId, 0.5m)],
            _ => [quality, availability]
        });
        var reader = new OperationalMetricReportReader(provider);
        var read = reader.ReadMetricDetailsAsync(fixture.ProjectionProcessorId, fixture.MachineId, period,
            OperationalMetricEvaluationContextKey.Unpartitioned,
            [BuiltInOperationalMetricDefinitions.AvailabilityId, BuiltInOperationalMetricDefinitions.QualityId], default);
        if (scenario == "valid")
        {
            var details = await read;
            Assert.Equal(2, details.Count);
            Assert.All(details, detail => Assert.Equal(fixture.Revision, detail.SourceRevision));
            Assert.Contains(details, detail => detail.Key == availability.Key && detail.Value == availability.Value);
            Assert.Contains(details, detail => detail.Key == quality.Key && detail.Value == quality.Value);
        }
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => read.AsTask());
        Assert.Equal(1, provider.BatchCount);
    }

    private sealed class BatchDetailReader(IReadOnlyList<OperationalMetricProjection> projections)
        : IOperationalMetricProjectionQueryReader
    {
        public int BatchCount { get; private set; }
        public ValueTask<IReadOnlyList<OperationalMetricProjection>> ReadDetailsAsync(
            OperationalMetricProjectionProcessorId processorId, IReadOnlyList<OperationalMetricEvaluationKey> keys,
            CancellationToken cancellationToken)
        {
            BatchCount++;
            Assert.Equal(2, keys.Count);
            return ValueTask.FromResult(projections);
        }
        public ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadPeriodSummariesAsync(
            OperationalMetricProjectionProcessorId processorId, MachineId machineId,
            OperationalMetricPeriodId periodId, OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken) => throw new InvalidOperationException();
        public ValueTask<OperationalMetricProjection?> ReadDetailAsync(
            OperationalMetricProjectionProcessorId processorId, OperationalMetricEvaluationKey key,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Single detail read is forbidden.");
    }

    private sealed class BatchOnlyQueryReader(
        IReadOnlyList<OperationalMetricProjectionSummary> summaries,
        CancellationTokenSource? cancellation = null) : IOperationalMetricProjectionQueryReader
    {
        public int BatchCount { get; private set; }
        public ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadPeriodsSummariesAsync(
            OperationalMetricProjectionProcessorId processorId, MachineId machineId,
            IReadOnlyList<OperationalMetricPeriodId> periodIds,
            OperationalMetricEvaluationContextKey contextKey, CancellationToken cancellationToken)
        {
            BatchCount++;
            cancellation?.Cancel();
            return ValueTask.FromResult(summaries);
        }
        public ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadPeriodSummariesAsync(
            OperationalMetricProjectionProcessorId processorId, MachineId machineId,
            OperationalMetricPeriodId periodId, OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Per-shift read is forbidden.");
        public ValueTask<OperationalMetricProjection?> ReadDetailAsync(
            OperationalMetricProjectionProcessorId processorId, OperationalMetricEvaluationKey key,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Detail read is forbidden.");
    }

    [Fact]
    public async Task ShiftSummaryReturnsCanonicalMetricsAtOneReportRevision()
    {
        var fixture = CreateFixture();
        var shift = Shift(fixture.SiteId);
        var period = new OperationalMetricPeriodId.Shift(shift);
        await SeedAsync(fixture,
        [
            Projection(fixture, period, BuiltInOperationalMetricDefinitions.QualityId, 0.9m),
            Projection(fixture, period, BuiltInOperationalMetricDefinitions.AvailabilityId, 0.75m),
        ]);

        var report = await fixture.Reader.ReadShiftAsync(
            fixture.ProjectionProcessorId,
            fixture.MachineId,
            shift,
            OperationalMetricEvaluationContextKey.Unpartitioned,
            CancellationToken.None);

        Assert.NotNull(report);
        Assert.Equal(fixture.Revision, report.SourceRevision);
        Assert.Collection(
            report.Metrics,
            metric => Assert.Equal(BuiltInOperationalMetricDefinitions.AvailabilityId, metric.DefinitionId),
            metric => Assert.Equal(BuiltInOperationalMetricDefinitions.QualityId, metric.DefinitionId));
    }

    [Fact]
    public async Task ProductionDaySummaryPreservesBusinessStatusWithoutEvidenceMaterialization()
    {
        var fixture = CreateFixture();
        var day = new ProductionDayId(fixture.SiteId, new DateOnly(2026, 8, 29));
        var period = new OperationalMetricPeriodId.ProductionDay(day);
        var performance = Projection(
            fixture,
            period,
            BuiltInOperationalMetricDefinitions.PerformanceId,
            OperationalMetricEvaluationStatus.InsufficientEvidence,
            null,
            OperationalMetricEvaluationReasonCode.MissingReferenceTime,
            "IdealProductionDuration");
        await SeedAsync(fixture, [performance]);

        var report = await fixture.Reader.ReadProductionDayAsync(
            fixture.ProjectionProcessorId,
            fixture.MachineId,
            day,
            OperationalMetricEvaluationContextKey.Unpartitioned,
            CancellationToken.None);

        Assert.NotNull(report);
        var metric = Assert.Single(report.Metrics);
        Assert.Equal(OperationalMetricEvaluationStatus.InsufficientEvidence, metric.Status);
        Assert.Null(metric.Value);
        Assert.Equal(OperationalMetricEvaluationReasonCode.MissingReferenceTime, metric.ReasonCode);
        Assert.Equal("IdealProductionDuration", metric.ReasonOperandName);
        Assert.Equal(fixture.Revision, report.SourceRevision);
    }

    [Fact]
    public async Task SummaryReadDoesNotLoadDetailEvidence()
    {
        var fixture = CreateFixture();
        var day = new ProductionDayId(fixture.SiteId, new DateOnly(2026, 8, 29));
        var period = new OperationalMetricPeriodId.ProductionDay(day);
        var projection = ProjectionWithComponentEvidence(
            fixture,
            period,
            BuiltInOperationalMetricDefinitions.AvailabilityId,
            0.75m);
        var queryReader = new CountingSplitQueryReader([new OperationalMetricProjectionSummary(projection)], projection);
        var reader = new OperationalMetricReportReader(queryReader);

        var report = await reader.ReadProductionDayAsync(
            fixture.ProjectionProcessorId,
            fixture.MachineId,
            day,
            OperationalMetricEvaluationContextKey.Unpartitioned,
            CancellationToken.None);

        Assert.NotNull(report);
        Assert.Equal(1, queryReader.SummaryReadCount);
        Assert.Equal(0, queryReader.DetailReadCount);
        Assert.DoesNotContain(
            typeof(OperationalMetricReportItem).GetProperties(),
            property => property.Name.Contains("Evidence", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExactVersionDetailLookupPreservesRecursiveLineage()
    {
        var fixture = CreateFixture();
        var day = new ProductionDayId(fixture.SiteId, new DateOnly(2026, 8, 29));
        var period = new OperationalMetricPeriodId.ProductionDay(day);
        var availability = ProjectionWithComponentEvidence(
            fixture,
            period,
            BuiltInOperationalMetricDefinitions.AvailabilityId,
            0.75m);
        var oee = new OperationalMetricProjection(
            fixture.ProjectionProcessorId,
            new OperationalMetricEvaluationKey(
                fixture.MachineId,
                period,
                BuiltInOperationalMetricDefinitions.OeeId,
                OperationalMetricEvaluationContextKey.Unpartitioned),
            OperationalMetricEvaluationStatus.Calculated,
            0.75m,
            OperationalMetricUnits.Ratio,
            null,
            null,
            fixture.Revision,
            dependencyEvidence:
            [
                new OperationalMetricDependencyProjectionEvidence(
                    "Availability",
                    BuiltInOperationalMetricDefinitions.AvailabilityId,
                    availability),
            ]);
        await SeedAsync(fixture, [availability, oee]);

        var detail = await fixture.Reader.ReadMetricDetailAsync(
            fixture.ProjectionProcessorId,
            fixture.MachineId,
            period,
            OperationalMetricEvaluationContextKey.Unpartitioned,
            BuiltInOperationalMetricDefinitions.OeeId,
            CancellationToken.None);

        Assert.NotNull(detail);
        Assert.Equal(BuiltInOperationalMetricDefinitions.OeeId, detail.Key.DefinitionId);
        var dependency = Assert.Single(detail.DependencyEvidence);
        Assert.Equal(BuiltInOperationalMetricDefinitions.AvailabilityId, dependency.DefinitionId);
        var component = Assert.Single(dependency.Projection.OperandEvidence);
        Assert.Equal(MetricInputKeys.ActualProductionTime, component.SourceIdentity.ComponentKey);
        Assert.Equal(fixture.Revision, component.SourceRevision);
    }

    [Fact]
    public async Task DetailLookupRequiresExactDefinitionVersion()
    {
        var fixture = CreateFixture();
        var day = new ProductionDayId(fixture.SiteId, new DateOnly(2026, 8, 29));
        var period = new OperationalMetricPeriodId.ProductionDay(day);
        await SeedAsync(fixture,
        [
            Projection(fixture, period, BuiltInOperationalMetricDefinitions.AvailabilityId, 0.75m),
        ]);

        var missing = await fixture.Reader.ReadMetricDetailAsync(
            fixture.ProjectionProcessorId,
            fixture.MachineId,
            period,
            OperationalMetricEvaluationContextKey.Unpartitioned,
            new OperationalMetricDefinitionId(CanonicalMetricKeys.Availability, "2.0"),
            CancellationToken.None);

        Assert.Null(missing);
    }

    [Fact]
    public async Task MixedSourceRevisionsFailPeriodSummary()
    {
        var fixture = CreateFixture();
        var day = new ProductionDayId(fixture.SiteId, new DateOnly(2026, 8, 29));
        var period = new OperationalMetricPeriodId.ProductionDay(day);
        var availability = Projection(fixture, period, BuiltInOperationalMetricDefinitions.AvailabilityId, 0.75m);
        var laterRevision = new MetricAggregationCheckpoint(
            fixture.Revision.ProcessorId,
            fixture.Revision.StreamId,
            new MetricInputPosition(fixture.Revision.Position.Value + 1));
        var quality = Projection(
            fixture,
            period,
            BuiltInOperationalMetricDefinitions.QualityId,
            OperationalMetricEvaluationStatus.Calculated,
            0.9m,
            null,
            null,
            laterRevision);
        var reader = new OperationalMetricReportReader(
            new FixedSummaryReader(
            [
                new OperationalMetricProjectionSummary(availability),
                new OperationalMetricProjectionSummary(quality),
            ]));

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await reader.ReadProductionDayAsync(
                fixture.ProjectionProcessorId,
                fixture.MachineId,
                day,
                OperationalMetricEvaluationContextKey.Unpartitioned,
                CancellationToken.None));
    }

    [Fact]
    public async Task MissingPeriodReturnsNullReport()
    {
        var fixture = CreateFixture();

        Assert.Null(await fixture.Reader.ReadProductionDayAsync(
            fixture.ProjectionProcessorId,
            fixture.MachineId,
            new ProductionDayId(fixture.SiteId, new DateOnly(2026, 8, 29)),
            OperationalMetricEvaluationContextKey.Unpartitioned,
            CancellationToken.None));
    }

    [Fact]
    public async Task ReportingQueryIsIsolatedByMachinePeriodContextAndProcessor()
    {
        var fixture = CreateFixture();
        var day = new ProductionDayId(fixture.SiteId, new DateOnly(2026, 8, 29));
        var period = new OperationalMetricPeriodId.ProductionDay(day);
        await SeedAsync(fixture,
        [
            Projection(fixture, period, BuiltInOperationalMetricDefinitions.AvailabilityId, 0.75m),
        ]);

        Assert.Null(await fixture.Reader.ReadProductionDayAsync(
            fixture.ProjectionProcessorId,
            MachineId.New(),
            day,
            OperationalMetricEvaluationContextKey.Unpartitioned,
            CancellationToken.None));
        Assert.Null(await fixture.Reader.ReadProductionDayAsync(
            new OperationalMetricProjectionProcessorId("projection-other"),
            fixture.MachineId,
            day,
            OperationalMetricEvaluationContextKey.Unpartitioned,
            CancellationToken.None));
        Assert.Null(await fixture.Reader.ReadProductionDayAsync(
            fixture.ProjectionProcessorId,
            fixture.MachineId,
            day,
            new OperationalMetricEvaluationContextKey
            {
                ProductionOrderId = new ProductionOrderId("order-1"),
            },
            CancellationToken.None));
    }

    [Fact]
    public async Task SummaryReaderReturningWrongIdentityFailsReportingRead()
    {
        var fixture = CreateFixture();
        var requestedDay = new ProductionDayId(fixture.SiteId, new DateOnly(2026, 8, 29));
        var wrongDay = new ProductionDayId(fixture.SiteId, new DateOnly(2026, 8, 30));
        var wrongProjection = Projection(
            fixture,
            new OperationalMetricPeriodId.ProductionDay(wrongDay),
            BuiltInOperationalMetricDefinitions.AvailabilityId,
            0.5m);
        var reader = new OperationalMetricReportReader(
            new FixedSummaryReader([new OperationalMetricProjectionSummary(wrongProjection)]));

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await reader.ReadProductionDayAsync(
                fixture.ProjectionProcessorId,
                fixture.MachineId,
                requestedDay,
                OperationalMetricEvaluationContextKey.Unpartitioned,
                CancellationToken.None));
    }

    [Fact]
    public async Task PreCancelledSummaryReadDoesNotQueryProjectionStore()
    {
        var fixture = CreateFixture();
        var queryReader = new CountingSplitQueryReader([], null);
        var reader = new OperationalMetricReportReader(queryReader);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await reader.ReadProductionDayAsync(
                fixture.ProjectionProcessorId,
                fixture.MachineId,
                new ProductionDayId(fixture.SiteId, new DateOnly(2026, 8, 29)),
                OperationalMetricEvaluationContextKey.Unpartitioned,
                cancellation.Token));

        Assert.Equal(0, queryReader.SummaryReadCount);
        Assert.Equal(0, queryReader.DetailReadCount);
    }

    private static ReportFixture CreateFixture()
    {
        var machineId = MachineId.New();
        var siteId = new SiteId("site-a");
        var aggregationProcessorId = new MetricAggregationProcessorId("aggregate-m01");
        var streamId = MetricInputStreamId.ForMachine(machineId);
        var revision = new MetricAggregationCheckpoint(
            aggregationProcessorId,
            streamId,
            new MetricInputPosition(10));
        var projectionProcessorId = new OperationalMetricProjectionProcessorId("projection-m01");
        var store = new InMemoryOperationalMetricProjectionStore();
        return new ReportFixture(
            machineId,
            siteId,
            revision,
            projectionProcessorId,
            store,
            new OperationalMetricReportReader(store));
    }

    private static ShiftOccurrenceId Shift(SiteId siteId) => new(
        siteId,
        new ShiftScheduleAssignmentId("schedule-a"),
        new ShiftId("shift-a"),
        new DateTimeOffset(2026, 8, 29, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 8, 29, 8, 0, 0, TimeSpan.Zero));

    private static OperationalMetricProjection Projection(
        ReportFixture fixture,
        OperationalMetricPeriodId periodId,
        OperationalMetricDefinitionId definitionId,
        decimal value) =>
        Projection(
            fixture,
            periodId,
            definitionId,
            OperationalMetricEvaluationStatus.Calculated,
            value,
            null,
            null);

    private static OperationalMetricProjection Projection(
        ReportFixture fixture,
        OperationalMetricPeriodId periodId,
        OperationalMetricDefinitionId definitionId,
        OperationalMetricEvaluationStatus status,
        decimal? value,
        OperationalMetricEvaluationReasonCode? reasonCode,
        string? reasonOperandName,
        MetricAggregationCheckpoint? sourceRevision = null) => new(
            fixture.ProjectionProcessorId,
            new OperationalMetricEvaluationKey(
                fixture.MachineId,
                periodId,
                definitionId,
                OperationalMetricEvaluationContextKey.Unpartitioned),
            status,
            value,
            OperationalMetricUnits.Ratio,
            reasonCode,
            reasonOperandName,
            sourceRevision ?? fixture.Revision);

    private static OperationalMetricProjection ProjectionWithComponentEvidence(
        ReportFixture fixture,
        OperationalMetricPeriodId periodId,
        OperationalMetricDefinitionId definitionId,
        decimal value)
    {
        var sourceIdentity = new OperationalMetricAggregateSourceIdentity(
            fixture.Revision.ProcessorId,
            fixture.MachineId,
            periodId,
            MetricInputKeys.ActualProductionTime);
        var evidence = new OperationalMetricComponentProjectionEvidence(
            "ActualProductionTime",
            sourceIdentity,
            fixture.Revision,
            MetricDimension.Duration,
            300m,
            MetricInputFactUnits.Seconds,
            1,
            new DateTimeOffset(2026, 8, 29, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 8, 29, 1, 0, 0, TimeSpan.Zero));
        return new OperationalMetricProjection(
            fixture.ProjectionProcessorId,
            new OperationalMetricEvaluationKey(
                fixture.MachineId,
                periodId,
                definitionId,
                OperationalMetricEvaluationContextKey.Unpartitioned),
            OperationalMetricEvaluationStatus.Calculated,
            value,
            OperationalMetricUnits.Ratio,
            null,
            null,
            fixture.Revision,
            [evidence]);
    }

    private static ValueTask SeedAsync(
        ReportFixture fixture,
        IReadOnlyList<OperationalMetricProjection> projections)
    {
        var manifest = new OperationalMetricProjectionBatchManifest(
            projections.Select(static projection => projection.Key));
        var checkpoint = new OperationalMetricProjectionCheckpoint(
            fixture.ProjectionProcessorId,
            fixture.Revision,
            manifest);
        return fixture.Store.CommitAsync(
            new OperationalMetricProjectionCommit(
                fixture.ProjectionProcessorId,
                null,
                checkpoint,
                projections),
            CancellationToken.None);
    }

    private sealed class FixedSummaryReader : IOperationalMetricProjectionQueryReader
    {
        private readonly IReadOnlyList<OperationalMetricProjectionSummary> _summaries;

        public FixedSummaryReader(IReadOnlyList<OperationalMetricProjectionSummary> summaries)
        {
            _summaries = summaries;
        }

        public ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadPeriodSummariesAsync(
            OperationalMetricProjectionProcessorId processorId,
            MachineId machineId,
            OperationalMetricPeriodId periodId,
            OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(_summaries);

        public ValueTask<OperationalMetricProjection?> ReadDetailAsync(
            OperationalMetricProjectionProcessorId processorId,
            OperationalMetricEvaluationKey key,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<OperationalMetricProjection?>(null);
    }

    private sealed class CountingSplitQueryReader : IOperationalMetricProjectionQueryReader
    {
        private readonly IReadOnlyList<OperationalMetricProjectionSummary> _summaries;
        private readonly OperationalMetricProjection? _detail;

        public CountingSplitQueryReader(
            IReadOnlyList<OperationalMetricProjectionSummary> summaries,
            OperationalMetricProjection? detail)
        {
            _summaries = summaries;
            _detail = detail;
        }

        public int SummaryReadCount { get; private set; }

        public int DetailReadCount { get; private set; }

        public ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadPeriodSummariesAsync(
            OperationalMetricProjectionProcessorId processorId,
            MachineId machineId,
            OperationalMetricPeriodId periodId,
            OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SummaryReadCount++;
            return ValueTask.FromResult(_summaries);
        }

        public ValueTask<OperationalMetricProjection?> ReadDetailAsync(
            OperationalMetricProjectionProcessorId processorId,
            OperationalMetricEvaluationKey key,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DetailReadCount++;
            return ValueTask.FromResult(_detail);
        }
    }

    private sealed record ReportFixture(
        MachineId MachineId,
        SiteId SiteId,
        MetricAggregationCheckpoint Revision,
        OperationalMetricProjectionProcessorId ProjectionProcessorId,
        InMemoryOperationalMetricProjectionStore Store,
        OperationalMetricReportReader Reader);
}
