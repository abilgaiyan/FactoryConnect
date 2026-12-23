using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class DowntimeReportReaderTests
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
        var reader = new DowntimeReportReader(new Rows([row, other]), new Evidence());
        Assert.Equal(2, (await reader.ReadAsync(selection, DowntimeReportLevel.Machine, default)).Count);
        foreach (var level in new[] { DowntimeReportLevel.Line, DowntimeReportLevel.Factory })
        {
            var report = Assert.Single(await reader.ReadAsync(selection, level, default));
            Assert.Equal(2, report.ExpectedOccurrences);
            Assert.Equal(0, report.QualifiedOccurrences);
            Assert.Null(report.Metrics);
        }
        var incomplete = new DowntimeReportReader(new Rows([row]), new Evidence());
        Assert.Empty(await incomplete.ReadAsync(selection, DowntimeReportLevel.Factory, default));
    }

    [Fact]
    public async Task RejectsDuplicateOccurrences()
    {
        var (query, row) = Fixture();
        var reader = new DowntimeReportReader(new Rows([row,row]), new Evidence());
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(query, DowntimeReportLevel.Machine, default).AsTask());
    }

    [Theory]
    [InlineData(DowntimeReportLevel.Machine)]
    [InlineData(DowntimeReportLevel.Line)]
    [InlineData(DowntimeReportLevel.Factory)]
    public async Task MixedRosterCoveragePreservesDateBoundaries(
        DowntimeReportLevel level)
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

        var reader = new DowntimeReportReader(
            new CoveredRows([row], [previous, next]),
            new Evidence());

        var result = Assert.Single(
            await reader.ReadAsync(selection, level, default));

        Assert.Equal(previousDay.BusinessDate, result.From);
        Assert.Equal(nextDay.BusinessDate, result.Through);
        Assert.Equal(1, result.ExpectedOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
        Assert.Null(result.Metrics);
    }

    [Theory]
    [InlineData(DowntimeReportLevel.Machine)]
    [InlineData(DowntimeReportLevel.Line)]
    [InlineData(DowntimeReportLevel.Factory)]
    public async Task EntirelyUnscheduledCoverageDoesNotInventDowntime(
        DowntimeReportLevel level)
    {
        var (query, row) = Fixture();
        var empty = new MachineShiftOccurrenceRoster(
            row.Source.MachineId, row.ProductionLineId,
            row.ProductionDayId,
            new MachineShiftOccurrenceRosterRevision(1), []);

        var reader = new DowntimeReportReader(
            new CoveredRows([], [empty]),
            new Evidence());

        var result = Assert.Single(
            await reader.ReadAsync(query, level, default));

        Assert.Equal(0, result.ExpectedOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
        Assert.Equal(row.ProductionDayId.BusinessDate, result.From);
        Assert.Equal(row.ProductionDayId.BusinessDate, result.Through);
        Assert.Null(result.Metrics);

        if (level == DowntimeReportLevel.Machine)
            Assert.Equal(row.Source.MachineId, result.MachineId);
        if (level == DowntimeReportLevel.Line)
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
            var reader = new DowntimeReportReader(
                invalid, new Evidence());

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                reader.ReadAsync(query, DowntimeReportLevel.Factory,
                    default).AsTask());
        }

        var nextDay = new ProductionDayId(
            row.ProductionDayId.SiteId,
            row.ProductionDayId.BusinessDate.AddDays(1));

        var selection = new ProductionDayShiftOperationalMetricQuery(
            [..query.Sources, new(row.Source, nextDay)],
            query.ContextKey);

        var incomplete = new DowntimeReportReader(
            new CoveredRows([], [empty]),
            new Evidence());

        Assert.Empty(await incomplete.ReadAsync(
            selection, DowntimeReportLevel.Factory, default));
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

        var reader = new DowntimeReportReader(
            new CoveredRows([row], [empty]),
            new Evidence());

        var machines = await reader.ReadAsync(
            selection, DowntimeReportLevel.Machine, default);
        Assert.Equal(2, machines.Count);

        var unscheduled = Assert.Single(machines,
            x => x.MachineId == otherSource.MachineId);
        Assert.Equal(0, unscheduled.ExpectedOccurrences);

        var lines = await reader.ReadAsync(
            selection, DowntimeReportLevel.Line, default);
        Assert.Equal(2, lines.Count);

        var unscheduledLine = Assert.Single(lines,
            x => x.ProductionLineId == otherLine);
        Assert.Equal(0, unscheduledLine.ExpectedOccurrences);

        var factory = Assert.Single(await reader.ReadAsync(
            selection, DowntimeReportLevel.Factory, default));

        Assert.Equal(1, factory.ExpectedOccurrences);
        Assert.Equal(0, factory.QualifiedOccurrences);
        Assert.Null(factory.Metrics);
    }

    [Fact]
    public async Task ReportDispatchesOneBatchWithExactCutsAndMissingSlots()
    {
        var (query, row) = Fixture();
        var other = new OperationalMetricReportingSource(MachineId.New(),
            new OperationalMetricProjectionProcessorId("other-projection"));
        MetricAggregationCheckpoint Cut(OperationalMetricReportingSource source, int position) =>
            new(new MetricAggregationProcessorId("aggregation"),
                new MetricInputStreamId(source.MachineId, "input"), new MetricInputPosition((ulong)position));
        var firstCut = Cut(row.Source, 1);
        var otherCut = Cut(other, 2);
        var first = new ProductionDayShiftOperationalMetricReport(row.Source, row.ProductionDayId,
            row.ProductionLineId, row.ShiftOccurrenceId, row.ContextKey, firstCut, []);
        var second = new ProductionDayShiftOperationalMetricReport(other, row.ProductionDayId,
            row.ProductionLineId, row.ShiftOccurrenceId, row.ContextKey, otherCut, []);
        var next = new ShiftOccurrenceId(row.ProductionDayId.SiteId,
            new ShiftScheduleAssignmentId("assignment"), new ShiftId("next"),
            row.ShiftOccurrenceId.EndsAtUtc, row.ShiftOccurrenceId.EndsAtUtc.AddHours(8));
        var missing = new ProductionDayShiftOperationalMetricReport(row.Source, row.ProductionDayId,
            row.ProductionLineId, next, row.ContextKey, null, []);
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [..query.Sources, new(other, row.ProductionDayId)], query.ContextKey);
        var batch = new RecordingBatch();
        var singles = new RecordingSingles();
        var rows = new Rows([first, missing, second]);
        var actual = Assert.Single(await new DowntimeReportReader(rows, batch)
            .ReadAsync(selection, DowntimeReportLevel.Factory, default));
        var expected = Assert.Single(await new DowntimeReportReader(rows, singles)
            .ReadAsync(selection, DowntimeReportLevel.Factory, default));
        Assert.Equal(1, batch.Calls);
        Assert.Equal(3, batch.Requests.Length);
        Assert.Null(batch.Requests[1]);
        Assert.Equal(firstCut, batch.Requests[0]!.SourceRevision);
        Assert.Equal(otherCut, batch.Requests[2]!.SourceRevision);
        Assert.Equal(row.Source.ProcessorId, batch.Requests[0]!.ProcessorId);
        Assert.Equal(other.ProcessorId, batch.Requests[2]!.ProcessorId);
        Assert.Equal(row.Source.MachineId, batch.Requests[0]!.MachineId);
        Assert.Equal(other.MachineId, batch.Requests[2]!.MachineId);
        Assert.Equal(2, singles.Calls);
        Assert.Equal(expected, actual);
        Assert.Equal(3, actual.ExpectedOccurrences);
        Assert.Equal(2, actual.QualifiedOccurrences);
        Assert.Null(actual.Metrics);
    }

    private sealed class RecordingBatch : IHistoricalShiftDowntimeReader
    {
        public int Calls { get; private set; }
        public ShiftOperationalMetricReport?[] Requests { get; private set; } = [];
        public Task<DowntimeReconciliationResult?> ReadAsync(ShiftOperationalMetricReport report,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Single dispatch forbidden.");
        public Task<IReadOnlyList<DowntimeReconciliationResult?>> ReadManyAsync(
            IReadOnlyList<ShiftOperationalMetricReport?> reports, CancellationToken cancellationToken)
        {
            Calls++;
            Requests = reports.ToArray();
            return Task.FromResult<IReadOnlyList<DowntimeReconciliationResult?>>(reports.Select(r =>
                r is null ? null : DowntimeReconciliation.Calculate([], [], 0)).ToArray());
        }
    }

    private sealed class RecordingSingles : IHistoricalShiftDowntimeReader
    {
        public int Calls { get; private set; }
        public Task<DowntimeReconciliationResult?> ReadAsync(ShiftOperationalMetricReport report,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<DowntimeReconciliationResult?>(DowntimeReconciliation.Calculate([], [], 0));
        }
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

    private sealed class Evidence : IHistoricalShiftDowntimeReader
    {
        public Task<DowntimeReconciliationResult?> ReadAsync(ShiftOperationalMetricReport report, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Missing revision must not trigger evidence reads.");
    }

    private sealed class Rows(IReadOnlyList<ProductionDayShiftOperationalMetricReport> rows) : IProductionDayShiftOperationalMetricReader
    {
        public ValueTask<IReadOnlyList<ProductionDayShiftOperationalMetricReport>> ReadAsync(
            ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken) => ValueTask.FromResult(rows);
    }
}
