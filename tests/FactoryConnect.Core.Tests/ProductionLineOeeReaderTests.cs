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

    [Fact]
    public async Task SelectedScopeCombinesHistoricalSitesAndLinesWithoutInventingEvidence()
    {
        var (query, row) = Fixture();
        var site = new SiteId("other-site");
        var day = new ProductionDayId(site, row.ProductionDayId.BusinessDate);
        var source = new OperationalMetricReportingSource(MachineId.New(), row.Source.ProcessorId);
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var shift = new ShiftOccurrenceId(site, new ShiftScheduleAssignmentId("other-assignment"),
            new ShiftId("shift"), start, start.AddHours(4));
        var other = new ProductionDayShiftOperationalMetricReport(source, day,
            new ProductionLineId("other-line"), shift, row.ContextKey, null, []);
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [.. query.Sources, new ProductionDayShiftReportingSource(source, day)], query.ContextKey);
        var reader = new ProductionLineOeeReader(new Rows([row, other]), new AggregateOeeEvidenceReader(null!));
        var result = await reader.ReadHistoricalSelectedAsync(selection, default);
        Assert.NotNull(result);
        Assert.Equal(day.BusinessDate, result.From);
        Assert.Equal(day.BusinessDate, result.Through);
        Assert.Equal(2, result.ExpectedOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
        Assert.Null(result.Metrics.Oee);
        Assert.Equal(2, (await reader.ReadHistoricalFactoryAsync(selection, default)).Count);
        var incomplete = new ProductionLineOeeReader(new Rows([row]), new AggregateOeeEvidenceReader(null!));
        Assert.Null(await incomplete.ReadHistoricalSelectedAsync(selection, default));
        Assert.Null(await incomplete.ReadCompletionQualifiedSelectedAsync(selection, default));
        var qualified = await reader.ReadCompletionQualifiedSelectedAsync(selection, default);
        Assert.NotNull(qualified);
        Assert.Equal(2, qualified.ExpectedOccurrences);
        Assert.Equal(0, qualified.QualifiedOccurrences);
        Assert.Null(qualified.Metrics.Oee);
        var duplicate = new ProductionLineOeeReader(new Rows([row, other, other]), new AggregateOeeEvidenceReader(null!));
        await Assert.ThrowsAsync<InvalidDataException>(() => duplicate.ReadHistoricalSelectedAsync(selection, default).AsTask());
    }

    [Fact]
    public async Task SelectedScopeRejectsDifferentDateWindowsAcrossSites()
    {
        var (query, row) = Fixture();
        var day = new ProductionDayId(new SiteId("other-site"), row.ProductionDayId.BusinessDate.AddDays(1));
        var source = new OperationalMetricReportingSource(MachineId.New(), row.Source.ProcessorId);
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [.. query.Sources, new ProductionDayShiftReportingSource(source, day)], query.ContextKey);
        var reader = new ProductionLineOeeReader(new Rows([]), new AggregateOeeEvidenceReader(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadHistoricalSelectedAsync(selection, default).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadCompletionQualifiedSelectedAsync(selection, default).AsTask());
    }

    [Fact]
    public async Task ExplicitEmptyRosterRetainsDateAndLineWithoutAddingExpectedShifts()
    {
        var (query, row) = Fixture();
        var nextDay = new ProductionDayId(row.ProductionDayId.SiteId, row.ProductionDayId.BusinessDate.AddDays(1));
        var empty = new MachineShiftOccurrenceRoster(row.Source.MachineId, row.ProductionLineId, nextDay,
            new MachineShiftOccurrenceRosterRevision(1), []);
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [..query.Sources, new(row.Source, nextDay)], query.ContextKey);
        var reader = new ProductionLineOeeReader(new CoveredRows([row], [empty]), new AggregateOeeEvidenceReader(null!));
        var machine = Assert.Single(await reader.ReadHistoricalMachinesAsync(selection, default));
        Assert.Equal(row.ProductionDayId.BusinessDate, machine.From);
        Assert.Equal(nextDay.BusinessDate, machine.Through);
        Assert.Equal(1, machine.ExpectedOccurrences);
        Assert.Equal(0, machine.QualifiedOccurrences);
        Assert.Null(machine.Metrics.Oee);
        var factory = await reader.ReadFactoryAsync(selection, default);
        Assert.Equal(2, factory.Count);
        var unscheduled = Assert.Single(factory, result => result.ProductionDayId == nextDay);
        Assert.Equal(0, unscheduled.ExpectedOccurrences);
        Assert.Equal(0, unscheduled.QualifiedOccurrences);
        Assert.Null(unscheduled.Metrics.Oee);
        var line = Assert.Single(await reader.ReadHistoricalLinesAsync(selection, default));
        Assert.Equal(row.ProductionLineId, line.ProductionLineId);
        Assert.Equal(nextDay.BusinessDate, line.Through);
        Assert.Equal(1, line.ExpectedOccurrences);
        var combined = await reader.ReadHistoricalSelectedAsync(selection, default);
        Assert.NotNull(combined);
        Assert.Equal(1, combined.ExpectedOccurrences);
        var period = await reader.ReadCompletionQualifiedSelectedAsync(selection, default);
        Assert.NotNull(period);
        Assert.Equal(nextDay.BusinessDate, period.Through);
        Assert.Equal(1, period.ExpectedOccurrences);
        Assert.Equal(0, period.QualifiedOccurrences);
        Assert.Null(period.Metrics.Oee);
        Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<OeeOccurrenceBlocker>>(period.Blockers));
    }

    [Fact]
    public async Task ExplicitEmptyRosterCannotMaskMissingOrContradictoryCoverage()
    {
        var (query, row) = Fixture();
        var empty = new MachineShiftOccurrenceRoster(row.Source.MachineId, row.ProductionLineId, row.ProductionDayId,
            new MachineShiftOccurrenceRosterRevision(1), []);
        var reader = new ProductionLineOeeReader(new CoveredRows([], [empty]), new AggregateOeeEvidenceReader(null!));
        var result = Assert.Single(await reader.ReadHistoricalMachinesAsync(query, default));
        Assert.Equal(0, result.ExpectedOccurrences);
        Assert.Equal(0, result.QualifiedOccurrences);
        Assert.Equal(new AggregateOeeResult(null, null, null, null), result.Metrics);
        foreach (var conflicting in new[] { new CoveredRows([row], [empty]), new CoveredRows([], [empty, empty]) })
        {
            var invalid = new ProductionLineOeeReader(conflicting, new AggregateOeeEvidenceReader(null!));
            await Assert.ThrowsAsync<InvalidDataException>(() => invalid.ReadHistoricalMachinesAsync(query, default).AsTask());
        }
        var otherSource = new OperationalMetricReportingSource(MachineId.New(), row.Source.ProcessorId);
        var selection = new ProductionDayShiftOperationalMetricQuery(
            [..query.Sources, new(otherSource, row.ProductionDayId)], query.ContextKey);
        Assert.Empty(await reader.ReadHistoricalMachinesAsync(selection, default));
    }

    [Fact]
    public async Task CompletionQualifiedSelectionRejectsOversizedMachineDayRequest()
    {
        var (query, row) = Fixture();
        var selections = Enumerable.Range(0, 101).Select(_ => new ProductionDayShiftReportingSource(
            new OperationalMetricReportingSource(MachineId.New(), row.Source.ProcessorId), row.ProductionDayId));
        var oversized = new ProductionDayShiftOperationalMetricQuery(selections, query.ContextKey);
        var reader = new ProductionLineOeeReader(new Rows([]), new AggregateOeeEvidenceReader(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadCompletionQualifiedSelectedAsync(oversized, default).AsTask());
    }

    [Fact]
    public async Task CompletionBlockerRetainsExactMissingProjectionIdentity()
    {
        var (query, row) = Fixture();
        var reader = new ProductionLineOeeReader(new Rows([row]), new AggregateOeeEvidenceReader(null!));
        var daily = Assert.Single(await reader.ReadCompletionQualifiedMachinesAsync(query, default));
        var blocker = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<OeeOccurrenceBlocker>>(daily.Blockers));
        Assert.Equal("MetricProjectionUnavailable", blocker.Code);
        Assert.Equal(row.Source, blocker.Source);
        Assert.Equal(row.ProductionDayId, blocker.ProductionDayId);
        Assert.Equal(row.ShiftOccurrenceId, blocker.ShiftOccurrenceId);
        Assert.Null(daily.Metrics.Oee);
        var period = await reader.ReadCompletionQualifiedSelectedAsync(query, default);
        Assert.NotNull(period);
        Assert.Equal(blocker, Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<OeeOccurrenceBlocker>>(period.Blockers)));
        Assert.Null(Assert.Single(await reader.ReadHistoricalMachinesAsync(query, default)).Blockers);
    }

    private sealed class CoveredRows(IReadOnlyList<ProductionDayShiftOperationalMetricReport> rows,
        IReadOnlyList<MachineShiftOccurrenceRoster> empty) : IProductionDayShiftOperationalMetricReader
    {
        public ValueTask<IReadOnlyList<ProductionDayShiftOperationalMetricReport>> ReadAsync(
            ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken) => ValueTask.FromResult(rows);

        public ValueTask<ProductionDayShiftRosterReadResult> ReadWithRosterCoverageAsync(
            ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ProductionDayShiftRosterReadResult(rows, empty));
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
