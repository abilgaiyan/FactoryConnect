using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class AggregateOeeEvidenceReaderTests
{
    [Fact]
    public async Task MissingMetricsDoNotReadOrInventOperands()
    {
        var machine = MachineId.New();
        var site = new SiteId("site");
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var shift = new ShiftOccurrenceId(site, new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"), start, start.AddHours(8));
        var revision = new MetricAggregationCheckpoint(new MetricAggregationProcessorId("aggregation"),
            new MetricInputStreamId(machine, "input"), new MetricInputPosition(1));
        var report = new ShiftOperationalMetricReport(new OperationalMetricProjectionProcessorId("projection"),
            machine, shift, OperationalMetricEvaluationContextKey.Unpartitioned, revision, []);
        var reader = new AggregateOeeEvidenceReader(new NoReads());
        Assert.Null(await reader.ReadAsync(report, default));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReadsExactMetricsInOneBatchAndRejectsStaleRevision(bool stale, bool multiShift)
    {
        var machine = MachineId.New();
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var shift = new ShiftOccurrenceId(new SiteId("site"), new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"), start, start.AddHours(8));
        var processor = new OperationalMetricProjectionProcessorId("projection");
        var revision = new MetricAggregationCheckpoint(new MetricAggregationProcessorId("aggregation"),
            new MetricInputStreamId(machine, "input"), new MetricInputPosition(1));
        var later = new MetricAggregationCheckpoint(revision.ProcessorId, revision.StreamId, new MetricInputPosition(2));
        (ShiftOperationalMetricReport Report, OperationalMetricProjection[] Projections) Build(ShiftOccurrenceId occurrence, bool staleOccurrence)
        {
            var period = new OperationalMetricPeriodId.Shift(occurrence);
            OperationalMetricComponentProjectionEvidence Operand(string name, string key, decimal value, bool quantity = false) =>
                new(name, new OperationalMetricAggregateSourceIdentity(revision.ProcessorId, machine, period, key),
                    revision, quantity ? MetricDimension.Quantity : MetricDimension.Duration, value,
                    quantity ? MetricInputFactUnits.Count : MetricInputFactUnits.Seconds, 1, occurrence.StartsAtUtc, occurrence.StartsAtUtc);
            OperationalMetricProjection Metric(OperationalMetricDefinitionId id, decimal value,
                MetricAggregationCheckpoint cut, params OperationalMetricComponentProjectionEvidence[] operands) =>
                new(processor, new OperationalMetricEvaluationKey(machine, period, id, OperationalMetricEvaluationContextKey.Unpartitioned),
                    OperationalMetricEvaluationStatus.Calculated, value, OperationalMetricUnits.Ratio, null, null, cut, operands);
            var projections = new[]
            {
                Metric(BuiltInOperationalMetricDefinitions.AvailabilityId, 0.8m, revision,
                    Operand("ActualProductionTime", MetricInputKeys.ActualProductionTime, 80),
                    Operand("PlannedOperatingTime", MetricInputKeys.PlannedOperatingTime, 100)),
                Metric(BuiltInOperationalMetricDefinitions.PerformanceId, 0.75m, revision,
                    Operand("ActualProductionTime", MetricInputKeys.ActualProductionTime, 80),
                    Operand("IdealProductionDuration", MetricInputKeys.ProductionReferenceTime, 60)),
                Metric(BuiltInOperationalMetricDefinitions.QualityId, 0.9m, revision,
                    Operand("GoodQuantity", MetricInputKeys.GoodQuantity, 9, true),
                    Operand("TotalQuantity", MetricInputKeys.ProducedQuantity, 10, true)),
                Metric(BuiltInOperationalMetricDefinitions.OeeId, 0.54m, revision)
            };
            projections[3] = new OperationalMetricProjection(processor, projections[3].Key,
                OperationalMetricEvaluationStatus.Calculated, 0.54m, OperationalMetricUnits.Ratio, null, null, revision,
                dependencyEvidence:
                [
                    new("Availability", projections[0].Key.DefinitionId, projections[0]),
                    new("Performance", projections[1].Key.DefinitionId, projections[1]),
                    new("Quality", projections[2].Key.DefinitionId, projections[2]),
                ]);
            var report = new ShiftOperationalMetricReport(processor, machine, occurrence,
                OperationalMetricEvaluationContextKey.Unpartitioned, revision,
                projections.Select(p => new OperationalMetricReportItem(new OperationalMetricProjectionSummary(p))));
            if (staleOccurrence)
                projections[3] = Metric(BuiltInOperationalMetricDefinitions.OeeId, 0.54m, later);
            return (report, projections);
        }

        var first = Build(shift, stale && !multiShift);
        var second = Build(new ShiftOccurrenceId(shift.SiteId, shift.ShiftScheduleAssignmentId,
            new ShiftId("second"), shift.EndsAtUtc, shift.EndsAtUtc.AddHours(8)), stale);
        var provider = new BatchReader(multiShift ? [.. first.Projections, .. second.Projections] : first.Projections);
        var reader = new AggregateOeeEvidenceReader(new OperationalMetricReportReader(provider));
        var expected = new AggregateOeeOperands(80, 100, 60, 9, 10);
        if (multiShift)
        {
            var actual = await reader.ReadManyAsync([first.Report, null, second.Report], default);
            Assert.Equal(3, actual.Count);
            Assert.Equal(expected, actual[0]);
            Assert.Null(actual[1]);
            if (stale) Assert.Null(actual[2]);
            else Assert.Equal(expected, actual[2]);

            var day = new ProductionDayId(shift.SiteId, new DateOnly(2026, 12, 1));
            var source = new OperationalMetricReportingSource(machine, processor);
            var query = new ProductionDayShiftOperationalMetricQuery([new(source, day)],
                OperationalMetricEvaluationContextKey.Unpartitioned);
            ProductionDayShiftOperationalMetricReport Row(ShiftOperationalMetricReport report) =>
                new(source, day, new ProductionLineId("line"), report.ShiftOccurrenceId,
                    report.ContextKey, report.SourceRevision, report.Metrics);
            var factoryProvider = new BatchReader([.. first.Projections, .. second.Projections]);
            var factory = new ProductionLineOeeReader(new Rows([Row(first.Report), Row(second.Report)]),
                new AggregateOeeEvidenceReader(new OperationalMetricReportReader(factoryProvider)));
            var aggregate = Assert.Single(await factory.ReadFactoryAsync(query, default));
            Assert.Equal(2, aggregate.ExpectedOccurrences);
            Assert.Equal(stale ? 1 : 2, aggregate.QualifiedOccurrences);
            if (stale) Assert.Null(aggregate.Metrics.Oee);
            else Assert.Equal(0.54m, aggregate.Metrics.Oee);
            Assert.Equal(1, factoryProvider.Calls);

            foreach (var acceptSecond in new[] { false, true })
            {
                var completionProvider = new BatchReader([.. first.Projections, .. second.Projections]);
                var qualifier = new CompletionQualifier(shift, acceptSecond);
                var daily = new ProductionLineOeeReader(new Rows([Row(first.Report), Row(second.Report)]),
                    new AggregateOeeEvidenceReader(new OperationalMetricReportReader(completionProvider)), qualifier);
                var result = Assert.Single(await daily.ReadCompletionQualifiedMachinesAsync(query, default));
                Assert.Equal(2, result.ExpectedOccurrences);
                Assert.Equal(stale || !acceptSecond ? 1 : 2, result.QualifiedOccurrences);
                if (stale || !acceptSecond) Assert.Null(result.Metrics.Oee);
                else Assert.Equal(0.54m, result.Metrics.Oee);
                Assert.Equal(1, completionProvider.Calls);
            }

            var noAuthority = new ProductionLineOeeReader(new Rows([Row(first.Report), Row(second.Report)]),
                new AggregateOeeEvidenceReader(new OperationalMetricReportReader(
                    new BatchReader([.. first.Projections, .. second.Projections]))));
            var withheld = Assert.Single(await noAuthority.ReadCompletionQualifiedMachinesAsync(query, default));
            Assert.Equal(0, withheld.QualifiedOccurrences);
            Assert.Null(withheld.Metrics.Oee);

            var nextDay = new ProductionDayId(day.SiteId, day.BusinessDate.AddDays(1));
            var next = Build(new ShiftOccurrenceId(shift.SiteId, shift.ShiftScheduleAssignmentId,
                shift.ShiftId, shift.StartsAtUtc.AddDays(1), shift.EndsAtUtc.AddDays(1)), false);
            var nextRow = new ProductionDayShiftOperationalMetricReport(source, nextDay, new ProductionLineId("line"),
                next.Report.ShiftOccurrenceId, next.Report.ContextKey, next.Report.SourceRevision, next.Report.Metrics);
            var range = new ProductionDayShiftOperationalMetricQuery([new(source, day), new(source, nextDay)],
                OperationalMetricEvaluationContextKey.Unpartitioned);
            foreach (var acceptOther in new[] { false, true })
            {
                var rangeProvider = new BatchReader([.. first.Projections, .. second.Projections, .. next.Projections]);
                var historical = new ProductionLineOeeReader(new Rows([Row(first.Report), Row(second.Report), nextRow]),
                    new AggregateOeeEvidenceReader(new OperationalMetricReportReader(rangeProvider)),
                    new CompletionQualifier(shift, acceptOther));
                var period = await historical.ReadCompletionQualifiedSelectedAsync(range, default);
                Assert.NotNull(period);
                Assert.Equal(day.BusinessDate, period.From);
                Assert.Equal(nextDay.BusinessDate, period.Through);
                Assert.Equal(3, period.ExpectedOccurrences);
                Assert.Equal(!acceptOther ? 1 : stale ? 2 : 3, period.QualifiedOccurrences);
                if (stale || !acceptOther) Assert.Equal(new AggregateOeeResult(null, null, null, null), period.Metrics);
                else Assert.Equal(0.54m, period.Metrics.Oee);
                Assert.Equal(1, rangeProvider.Calls);
            }
        }
        else
        {
            var actual = await reader.ReadAsync(first.Report, default);
            if (stale) Assert.Null(actual);
            else Assert.Equal(expected, actual);
        }
        Assert.Equal(1, provider.Calls);
        var strictProvider = new BatchReader(multiShift ? [.. first.Projections, .. second.Projections] : first.Projections);
        var strictReader = new AggregateOeeEvidenceReader(new OperationalMetricReportReader(strictProvider));
        var strict = await strictReader.ReadManyAsync(multiShift ? [first.Report, second.Report] : [first.Report],
            default, requireExactDependencies: true);
        Assert.Equal(stale && !multiShift ? null : expected, strict[0]);
        if (multiShift) Assert.Equal(stale ? null : expected, strict[1]);
        Assert.Equal(1, strictProvider.Calls);
    }

    [Theory]
    [InlineData("zero-running", true)]
    [InlineData("running", true)]
    [InlineData("missing-quantity", false)]
    [InlineData("nonzero-ideal", false)]
    [InlineData("wrong-reason", false)]
    [InlineData("missing-dependency", false)]
    [InlineData("different-dependency", false)]
    public async Task OnlyExplicitCoherentZeroProductionQualifiesForWeightedOee(string scenario, bool qualifies)
    {
        var machine = MachineId.New();
        var site = new SiteId("site");
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var shift = new ShiftOccurrenceId(site, new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"), start, start.AddHours(8));
        var period = new OperationalMetricPeriodId.Shift(shift);
        var processor = new OperationalMetricProjectionProcessorId("projection");
        var revision = new MetricAggregationCheckpoint(new MetricAggregationProcessorId("aggregation"),
            new MetricInputStreamId(machine, "input"), new MetricInputPosition(1));
        var context = OperationalMetricEvaluationContextKey.Unpartitioned;
        var actual = scenario == "running" ? 20m : 0m;
        OperationalMetricComponentProjectionEvidence Operand(string name, string key, decimal value, bool quantity = false) =>
            new(name, new OperationalMetricAggregateSourceIdentity(revision.ProcessorId, machine, period, key),
                revision, quantity ? MetricDimension.Quantity : MetricDimension.Duration, value,
                quantity ? MetricInputFactUnits.Count : MetricInputFactUnits.Seconds, 1, start, start);
        OperationalMetricProjection Ratio(OperationalMetricDefinitionId id, decimal? value,
            string? denominator, params OperationalMetricComponentProjectionEvidence[] operands) =>
            new(processor, new OperationalMetricEvaluationKey(machine, period, id, context),
                value is null ? OperationalMetricEvaluationStatus.Unavailable : OperationalMetricEvaluationStatus.Calculated,
                value, OperationalMetricUnits.Ratio,
                value is null ? OperationalMetricEvaluationReasonCode.ZeroDenominator : null,
                denominator, revision, operands);
        var availability = Ratio(BuiltInOperationalMetricDefinitions.AvailabilityId, actual / 100, null,
            Operand("ActualProductionTime", MetricInputKeys.ActualProductionTime, actual),
            Operand("PlannedOperatingTime", MetricInputKeys.PlannedOperatingTime, 100));
        var performance = Ratio(BuiltInOperationalMetricDefinitions.PerformanceId, actual == 0 ? null : 0m,
            actual == 0 ? "ActualProductionTime" : null,
            Operand("ActualProductionTime", MetricInputKeys.ActualProductionTime, actual),
            Operand("IdealProductionDuration", MetricInputKeys.ProductionReferenceTime, scenario == "nonzero-ideal" ? 1 : 0));
        var good = Operand("GoodQuantity", MetricInputKeys.GoodQuantity, 0, true);
        var total = Operand("TotalQuantity", MetricInputKeys.ProducedQuantity, 0, true);
        var quality = Ratio(BuiltInOperationalMetricDefinitions.QualityId, null,
            scenario == "wrong-reason" ? "GoodQuantity" : "TotalQuantity",
            scenario == "missing-quantity" ? [good] : [good, total]);
        var qualityDependency = scenario == "different-dependency"
            ? Ratio(BuiltInOperationalMetricDefinitions.QualityId, null, "TotalQuantity",
                good, Operand("TotalQuantity", MetricInputKeys.ProducedQuantity, 1, true))
            : quality;
        var dependencies = new List<OperationalMetricDependencyProjectionEvidence>
        {
            new("Availability", availability.Key.DefinitionId, availability),
            new("Performance", performance.Key.DefinitionId, performance),
        };
        if (scenario != "missing-dependency")
            dependencies.Add(new("Quality", quality.Key.DefinitionId, qualityDependency));
        var oee = new OperationalMetricProjection(processor,
            new OperationalMetricEvaluationKey(machine, period, BuiltInOperationalMetricDefinitions.OeeId, context),
            OperationalMetricEvaluationStatus.Unavailable, null, OperationalMetricUnits.Ratio,
            OperationalMetricEvaluationReasonCode.DependencyUnavailable, actual == 0 ? "Performance" : "Quality",
            revision, dependencyEvidence: dependencies);
        OperationalMetricProjection[] projections = [availability, performance, quality, oee];
        var report = new ShiftOperationalMetricReport(processor, machine, shift, context, revision,
            projections.Select(p => new OperationalMetricReportItem(new OperationalMetricProjectionSummary(p))));
        var provider = new BatchReader(projections);
        var reader = new AggregateOeeEvidenceReader(new OperationalMetricReportReader(provider));
        var result = await reader.ReadAsync(report, default);
        Assert.Equal(1, provider.Calls);
        if (qualifies)
        {
            Assert.Equal(new AggregateOeeOperands(actual, 100, 0, 0, 0), result);
            Assert.Null(AggregateOeeCalculator.Calculate([result]).Oee);
            var weighted = AggregateOeeCalculator.Calculate([new(80, 100, 60, 9, 10), result]);
            Assert.Equal(actual == 0 ? 0.4m : 0.5m, weighted.Availability);
            Assert.Equal(0.27m, weighted.Oee);
        }
        else
        {
            Assert.Null(result);
            Assert.Null(AggregateOeeCalculator.Calculate([new(80, 100, 60, 9, 10), result]).Oee);
        }
    }

    private sealed class CompletionQualifier(ShiftOccurrenceId first, bool acceptSecond) : IShiftCompletionOeeQualifier
    {
        public ValueTask<bool> IsQualifiedAsync(ProductionDayShiftOperationalMetricReport report,
            AggregateOeeOperands operands, CancellationToken cancellationToken)
        {
            Assert.NotNull(report.SourceRevision);
            Assert.Equal(new AggregateOeeOperands(80, 100, 60, 9, 10), operands);
            return ValueTask.FromResult(report.ShiftOccurrenceId == first || acceptSecond);
        }
    }

    private sealed class Rows(IReadOnlyList<ProductionDayShiftOperationalMetricReport> rows)
        : IProductionDayShiftOperationalMetricReader
    {
        public ValueTask<IReadOnlyList<ProductionDayShiftOperationalMetricReport>> ReadAsync(
            ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken) =>
            ValueTask.FromResult(rows);
    }

    private sealed class BatchReader(IReadOnlyList<OperationalMetricProjection> projections)
        : IOperationalMetricProjectionQueryReader
    {
        public int Calls { get; private set; }
        public ValueTask<IReadOnlyList<OperationalMetricProjection>> ReadDetailsAsync(
            OperationalMetricProjectionProcessorId processorId, IReadOnlyList<OperationalMetricEvaluationKey> keys,
            CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(projections.Count, keys.Count);
            Assert.All(projections, projection => Assert.Contains(projection.Key, keys));
            return ValueTask.FromResult(projections);
        }
        public ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadPeriodSummariesAsync(
            OperationalMetricProjectionProcessorId processorId, MachineId machineId,
            OperationalMetricPeriodId periodId, OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken) => throw new InvalidOperationException();
        public ValueTask<OperationalMetricProjection?> ReadDetailAsync(OperationalMetricProjectionProcessorId processorId,
            OperationalMetricEvaluationKey key, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private sealed class NoReads : IOperationalMetricReportReader
    {
        public ValueTask<ShiftOperationalMetricReport?> ReadShiftAsync(OperationalMetricProjectionProcessorId processorId,
            MachineId machineId, ShiftOccurrenceId shiftOccurrenceId, OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken) => throw new InvalidOperationException();
        public ValueTask<ProductionDayOperationalMetricReport?> ReadProductionDayAsync(OperationalMetricProjectionProcessorId processorId,
            MachineId machineId, ProductionDayId productionDayId, OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken) => throw new InvalidOperationException();
        public ValueTask<OperationalMetricReportDetail?> ReadMetricDetailAsync(OperationalMetricProjectionProcessorId processorId,
            MachineId machineId, OperationalMetricPeriodId periodId, OperationalMetricEvaluationContextKey contextKey,
            OperationalMetricDefinitionId definitionId, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
