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

    [Theory]
    [InlineData(AvailabilityLossReportLevel.Machine)]
    [InlineData(AvailabilityLossReportLevel.Line)]
    [InlineData(AvailabilityLossReportLevel.Factory)]
    public async Task MixedRosterCoveragePreservesDateBoundaries(
        AvailabilityLossReportLevel level)
    {
        var (query, row) = Fixture();
        var previousDay = new ProductionDayId(
            row.ProductionDayId.SiteId,
            row.ProductionDayId.BusinessDate.AddDays(-1));
        var nextDay = new ProductionDayId(
            row.ProductionDayId.SiteId,
            row.ProductionDayId.BusinessDate.AddDays(1));

        var previous = new MachineShiftOccurrenceRoster(
            row.Source.MachineId, row.ProductionLineId,
            previousDay, new MachineShiftOccurrenceRosterRevision(1), []);
        var next = new MachineShiftOccurrenceRoster(
            row.Source.MachineId, row.ProductionLineId,
            nextDay, new MachineShiftOccurrenceRosterRevision(1), []);

        var selection = new ProductionDayShiftOperationalMetricQuery(
            [new(row.Source, previousDay), ..query.Sources,
                new(row.Source, nextDay)], query.ContextKey);

        var reader = new AvailabilityLossReportReader(
            new CoveredRows([row], [previous, next]),
            new AvailabilityLossEvidenceReader(null!));

        var result = Assert.Single(
            await reader.ReadAsync(selection, level, default));

        Assert.Equal(previousDay.BusinessDate, result.From);
        Assert.Equal(nextDay.BusinessDate, result.Through);
        Assert.Equal(1, result.ExpectedOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
        Assert.Equal(new AvailabilityLossResult(
            null, null, null, null), result.Metrics);
    }

    [Theory]
    [InlineData(AvailabilityLossReportLevel.Machine)]
    [InlineData(AvailabilityLossReportLevel.Line)]
    [InlineData(AvailabilityLossReportLevel.Factory)]
    public async Task EntirelyUnscheduledCoverageDoesNotInventDurations(
        AvailabilityLossReportLevel level)
    {
        var (query, row) = Fixture();
        var empty = new MachineShiftOccurrenceRoster(
            row.Source.MachineId, row.ProductionLineId,
            row.ProductionDayId,
            new MachineShiftOccurrenceRosterRevision(1), []);

        var reader = new AvailabilityLossReportReader(
            new CoveredRows([], [empty]),
            new AvailabilityLossEvidenceReader(null!));

        var result = Assert.Single(
            await reader.ReadAsync(query, level, default));

        Assert.Equal(0, result.ExpectedOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
        Assert.Equal(row.ProductionDayId.BusinessDate, result.From);
        Assert.Equal(row.ProductionDayId.BusinessDate, result.Through);
        Assert.Equal(new AvailabilityLossResult(
            null, null, null, null), result.Metrics);

        if (level == AvailabilityLossReportLevel.Machine)
            Assert.Equal(row.Source.MachineId, result.MachineId);
        if (level == AvailabilityLossReportLevel.Line)
            Assert.Equal(row.ProductionLineId, result.ProductionLineId);
    }

    [Fact]
    public async Task EmptyCoverageCannotMaskMissingOrConflictingCoverage()
    {
        var (query, row) = Fixture();

        var empty = new MachineShiftOccurrenceRoster(
            row.Source.MachineId, row.ProductionLineId,
            row.ProductionDayId,
            new MachineShiftOccurrenceRosterRevision(1), []);

        var foreign = new MachineShiftOccurrenceRoster(
            MachineId.New(), row.ProductionLineId,
            row.ProductionDayId,
            new MachineShiftOccurrenceRosterRevision(1), []);

        foreach (var invalid in new[]
        {
            new CoveredRows([row], [empty]),
            new CoveredRows([], [empty, empty]),
            new CoveredRows([], [foreign])
        })
        {
            var reader = new AvailabilityLossReportReader(
                invalid, new AvailabilityLossEvidenceReader(null!));

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                reader.ReadAsync(query, AvailabilityLossReportLevel.Factory,
                    default).AsTask());
        }

        var nextDay = new ProductionDayId(
            row.ProductionDayId.SiteId,
            row.ProductionDayId.BusinessDate.AddDays(1));

        var selection = new ProductionDayShiftOperationalMetricQuery(
            [..query.Sources, new(row.Source, nextDay)],
            query.ContextKey);

        var incomplete = new AvailabilityLossReportReader(
            new CoveredRows([], [empty]),
            new AvailabilityLossEvidenceReader(null!));

        Assert.Empty(await incomplete.ReadAsync(
            selection, AvailabilityLossReportLevel.Factory, default));
    }

    [Fact]
    public async Task UnscheduledMachineRetainsHistoricalLineMembership()
    {
        var (query, row) = Fixture();
        var otherSource = new OperationalMetricReportingSource(
            MachineId.New(), row.Source.ProcessorId);
        var otherLine = new ProductionLineId("other-line");

        var empty = new MachineShiftOccurrenceRoster(
            otherSource.MachineId, otherLine,
            row.ProductionDayId,
            new MachineShiftOccurrenceRosterRevision(1), []);

        var selection = new ProductionDayShiftOperationalMetricQuery(
            [..query.Sources, new(otherSource, row.ProductionDayId)],
            query.ContextKey);

        var reader = new AvailabilityLossReportReader(
            new CoveredRows([row], [empty]),
            new AvailabilityLossEvidenceReader(null!));

        var machines = await reader.ReadAsync(
            selection, AvailabilityLossReportLevel.Machine, default);
        Assert.Equal(2, machines.Count);

        var unscheduled = Assert.Single(machines,
            x => x.MachineId == otherSource.MachineId);
        Assert.Equal(0, unscheduled.ExpectedOccurrences);

        var lines = await reader.ReadAsync(
            selection, AvailabilityLossReportLevel.Line, default);
        Assert.Equal(2, lines.Count);

        var unscheduledLine = Assert.Single(lines,
            x => x.ProductionLineId == otherLine);
        Assert.Equal(0, unscheduledLine.ExpectedOccurrences);

        var factory = Assert.Single(await reader.ReadAsync(
            selection, AvailabilityLossReportLevel.Factory, default));

        Assert.Equal(1, factory.ExpectedOccurrences);
        Assert.Equal(0, factory.QualifiedOccurrences);
        Assert.Null(factory.Metrics.NonRunningPlannedSeconds);
    }

    private sealed class CoveredRows(
        IReadOnlyList<ProductionDayShiftOperationalMetricReport> rows,
        IReadOnlyList<MachineShiftOccurrenceRoster> emptyRosters)
        : IProductionDayShiftOperationalMetricReader
    {
        public ValueTask<IReadOnlyList<ProductionDayShiftOperationalMetricReport>> ReadAsync(
            ProductionDayShiftOperationalMetricQuery query,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(rows);

        public ValueTask<ProductionDayShiftRosterReadResult> ReadWithRosterCoverageAsync(
            ProductionDayShiftOperationalMetricQuery query,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(
                new ProductionDayShiftRosterReadResult(rows, emptyRosters));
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
