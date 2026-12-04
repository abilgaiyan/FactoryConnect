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
