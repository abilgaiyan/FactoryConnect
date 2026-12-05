using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class AvailabilityLossReportReaderTests
{
    [Fact]
    public async Task GroupsByRequestedLevelWithoutInventingQuantities()
    {
        var (query, row) = Fixture();
        var source = new OperationalMetricReportingSource(MachineId.New(), row.Source.ProcessorId);
        var other = new ProductionDayShiftOperationalMetricReport(source, row.ProductionDayId,
            row.ProductionLineId, row.ShiftOccurrenceId, row.ContextKey, null, []);
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [..query.Sources, new ProductionDayShiftReportingSource(source, row.ProductionDayId)], query.ContextKey);
        var reader = new AvailabilityLossReportReader(new Rows([row, other]), new AvailabilityLossEvidenceReader(null!));
        Assert.Equal(2, (await reader.ReadAsync(selection, AvailabilityLossReportLevel.Machine, default)).Count);
        foreach (var level in new[] { AvailabilityLossReportLevel.Line, AvailabilityLossReportLevel.Factory })
        {
            var report = Assert.Single(await reader.ReadAsync(selection, level, default));
            Assert.Equal(2, report.ExpectedOccurrences);
            Assert.Equal(0, report.QualifiedOccurrences);
            Assert.Null(report.Metrics.NonRunningPlannedSeconds);
        }
        var incomplete = new AvailabilityLossReportReader(new Rows([row]), new AvailabilityLossEvidenceReader(null!));
        Assert.Empty(await incomplete.ReadAsync(selection, AvailabilityLossReportLevel.Factory, default));
    }

    [Fact]
    public async Task RejectsDuplicateOccurrences()
    {
        var (query, row) = Fixture();
        var reader = new AvailabilityLossReportReader(new Rows([row,row]), new AvailabilityLossEvidenceReader(null!));
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(query, AvailabilityLossReportLevel.Machine, default).AsTask());
    }

    private static (ProductionDayShiftOperationalMetricQuery, ProductionDayShiftOperationalMetricReport) Fixture()
    {
        var site = new SiteId("site");
        var day = new ProductionDayId(site, new DateOnly(2026, 12, 1));
        var source = new OperationalMetricReportingSource(MachineId.New(), new OperationalMetricProjectionProcessorId("projection"));
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var shift = new ShiftOccurrenceId(site, new ShiftScheduleAssignmentId("assignment"), new ShiftId("shift"), start, start.AddHours(8));
        var context = OperationalMetricEvaluationContextKey.Unpartitioned;
        return (new([new(source, day)], context), new(source, day, new ProductionLineId("line"), shift, context, null, []));
    }

    private sealed class Rows(IReadOnlyList<ProductionDayShiftOperationalMetricReport> rows) : IProductionDayShiftOperationalMetricReader
    {
        public ValueTask<IReadOnlyList<ProductionDayShiftOperationalMetricReport>> ReadAsync(
            ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken) => ValueTask.FromResult(rows);
    }
}
