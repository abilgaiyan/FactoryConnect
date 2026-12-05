using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class ProductionLineOeeReaderTests
{
    [Fact]
    public async Task MissingPublicationRetainsLineAndOccurrenceCount()
    {
        var (query, row) = Fixture();
        var reader = new ProductionLineOeeReader(new Rows([row]), new AggregateOeeEvidenceReader(null!));
        var result = Assert.Single(await reader.ReadAsync(query, default));
        Assert.Equal(row.ProductionLineId, result.ProductionLineId);
        Assert.Equal(1, result.ExpectedOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
        Assert.Null(result.Metrics.Oee);
    }

    [Fact]
    public async Task DuplicateOccurrenceFailsInsteadOfDoubleCounting()
    {
        var (query, row) = Fixture();
        var reader = new ProductionLineOeeReader(new Rows([row, row]), new AggregateOeeEvidenceReader(null!));
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(query, default).AsTask());
    }

    [Fact]
    public async Task EmptyRosterDoesNotInventLineMembership()
    {
        var (query, _) = Fixture();
        var reader = new ProductionLineOeeReader(new Rows([]), new AggregateOeeEvidenceReader(null!));
        Assert.Empty(await reader.ReadAsync(query, default));
    }

    [Fact]
    public async Task FactoryGroupsMultipleLinesWithoutInventingMissingEvidence()
    {
        var (query, row) = Fixture();
        var otherSource = new OperationalMetricReportingSource(MachineId.New(), row.Source.ProcessorId);
        var other = new ProductionDayShiftOperationalMetricReport(otherSource, row.ProductionDayId,
            new ProductionLineId("other-line"), row.ShiftOccurrenceId, row.ContextKey, null, []);
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [.. query.Sources, new ProductionDayShiftReportingSource(otherSource, row.ProductionDayId)], query.ContextKey);
        var reader = new ProductionLineOeeReader(new Rows([row, other]), new AggregateOeeEvidenceReader(null!));
        var result = Assert.Single(await reader.ReadFactoryAsync(selection, default));
        Assert.Equal(row.ProductionDayId, result.ProductionDayId);
        Assert.Equal(2, result.ExpectedOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
        Assert.Null(result.Metrics.Oee);
        Assert.Equal(2, (await reader.ReadAsync(selection, default)).Count);
    }

    [Fact]
    public async Task FactoryRejectsDuplicateOccurrences()
    {
        var (query, row) = Fixture();
        var reader = new ProductionLineOeeReader(new Rows([row, row]), new AggregateOeeEvidenceReader(null!));
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadFactoryAsync(query, default).AsTask());
    }

    [Fact]
    public async Task HistoricalFactoryRetainsMissingEvidenceAcrossDays()
    {
        var (query, row) = Fixture();
        var day = new ProductionDayId(row.ProductionDayId.SiteId, new DateOnly(2026, 12, 2));
        var start = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        var shift = new ShiftOccurrenceId(day.SiteId, new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"), start, start.AddHours(8));
        var other = new ProductionDayShiftOperationalMetricReport(row.Source, day,
            row.ProductionLineId, shift, row.ContextKey, null, []);
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [.. query.Sources, new ProductionDayShiftReportingSource(row.Source, day)], query.ContextKey);
        var reader = new ProductionLineOeeReader(new Rows([row, other]), new AggregateOeeEvidenceReader(null!));
        var result = Assert.Single(await reader.ReadHistoricalFactoryAsync(selection, default));
        Assert.Equal(row.ProductionDayId.BusinessDate, result.From);
        Assert.Equal(day.BusinessDate, result.Through);
        Assert.Equal(2, result.ExpectedOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
        Assert.Null(result.Metrics.Oee);
        var incomplete = new ProductionLineOeeReader(new Rows([row]), new AggregateOeeEvidenceReader(null!));
        Assert.Empty(await incomplete.ReadHistoricalFactoryAsync(selection, default));
    }

    [Fact]
    public async Task HistoricalFactoryRejectsNoncontiguousDates()
    {
        var (query, row) = Fixture();
        var day = new ProductionDayId(row.ProductionDayId.SiteId, new DateOnly(2026, 12, 3));
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [.. query.Sources, new ProductionDayShiftReportingSource(row.Source, day)], query.ContextKey);
        var reader = new ProductionLineOeeReader(new Rows([]), new AggregateOeeEvidenceReader(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadHistoricalFactoryAsync(selection, default).AsTask());
    }

    [Fact]
    public async Task HistoricalMachineAndLineGroupsPreserveMissingEvidence()
    {
        var (query, row) = Fixture();
        var otherSource = new OperationalMetricReportingSource(MachineId.New(), row.Source.ProcessorId);
        var other = new ProductionDayShiftOperationalMetricReport(otherSource, row.ProductionDayId,
            row.ProductionLineId, row.ShiftOccurrenceId, row.ContextKey, null, []);
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [.. query.Sources, new ProductionDayShiftReportingSource(otherSource, row.ProductionDayId)], query.ContextKey);
        var reader = new ProductionLineOeeReader(new Rows([row, other]), new AggregateOeeEvidenceReader(null!));
        var machines = await reader.ReadHistoricalMachinesAsync(selection, default);
        Assert.Equal(2, machines.Count);
        Assert.All(machines, machine => {
            Assert.Equal(1, machine.ExpectedOccurrences);
            Assert.Null(machine.Metrics.Oee);
        });
        var line = Assert.Single(await reader.ReadHistoricalLinesAsync(selection, default));
        Assert.Equal(2, line.ExpectedOccurrences);
        Assert.Equal(0, line.QualifiedOccurrences);
        Assert.Null(line.Metrics.Oee);
        var incomplete = new ProductionLineOeeReader(new Rows([row]), new AggregateOeeEvidenceReader(null!));
        Assert.Empty(await incomplete.ReadHistoricalMachinesAsync(selection, default));
        Assert.Empty(await incomplete.ReadHistoricalLinesAsync(selection, default));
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
