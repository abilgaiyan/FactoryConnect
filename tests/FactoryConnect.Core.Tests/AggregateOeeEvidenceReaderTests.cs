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
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsFourMetricsInOneBatchAndRejectsStaleRevision(bool stale)
    {
        var machine = MachineId.New();
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var shift = new ShiftOccurrenceId(new SiteId("site"), new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"), start, start.AddHours(8));
        var period = new OperationalMetricPeriodId.Shift(shift);
        var processor = new OperationalMetricProjectionProcessorId("projection");
        var revision = new MetricAggregationCheckpoint(new MetricAggregationProcessorId("aggregation"),
            new MetricInputStreamId(machine, "input"), new MetricInputPosition(1));
        var later = new MetricAggregationCheckpoint(revision.ProcessorId, revision.StreamId, new MetricInputPosition(2));
        OperationalMetricComponentProjectionEvidence Operand(string name, string key, decimal value, bool quantity = false) =>
            new(name, new OperationalMetricAggregateSourceIdentity(revision.ProcessorId, machine, period, key),
                revision, quantity ? MetricDimension.Quantity : MetricDimension.Duration, value,
                quantity ? MetricInputFactUnits.Count : MetricInputFactUnits.Seconds, 1, start, start);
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
        var report = new ShiftOperationalMetricReport(processor, machine, shift,
            OperationalMetricEvaluationContextKey.Unpartitioned, revision,
            projections.Select(p => new OperationalMetricReportItem(new OperationalMetricProjectionSummary(p))));
        if (stale)
            projections[3] = Metric(BuiltInOperationalMetricDefinitions.OeeId, 0.54m, later);
        var provider = new BatchReader(projections);
        var reader = new AggregateOeeEvidenceReader(new OperationalMetricReportReader(provider));
        var actual = await reader.ReadAsync(report, default);
        Assert.Equal(1, provider.Calls);
        if (stale) Assert.Null(actual);
        else Assert.Equal(new AggregateOeeOperands(80, 100, 60, 9, 10), actual);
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
            Assert.Equal(4, keys.Count);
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
