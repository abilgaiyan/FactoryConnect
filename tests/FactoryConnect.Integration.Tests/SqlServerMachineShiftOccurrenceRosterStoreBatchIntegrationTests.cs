using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerMachineShiftOccurrenceRosterStoreBatchIntegrationTests :
    IClassFixture<SqlServerTestDatabaseFixture>
{
    private readonly SqlServerTestDatabaseFixture _fixture;

    public SqlServerMachineShiftOccurrenceRosterStoreBatchIntegrationTests(
        SqlServerTestDatabaseFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task BatchPreservesMissingEmptyScheduledAndDuplicateIdentitiesAcrossChunks()
    {
        var store = new SqlServerMachineShiftOccurrenceRosterStore(_fixture.ConnectionString);
        var machine = MachineId.New();
        var day = new ProductionDayId(new SiteId("BATCH-ROSTER"), new DateOnly(2026, 9, 20));
        var line = new ProductionLineId("BATCH-LINE");
        var shift = new ShiftOccurrenceId(day.SiteId,
            new ShiftScheduleAssignmentId("BATCH-ASSIGN"), new ShiftId("BATCH-SHIFT"),
            new DateTimeOffset(2026, 9, 20, 6, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 9, 20, 14, 0, 0, TimeSpan.Zero));
        await store.CommitAsync(new MachineShiftOccurrenceRosterCommit(null,
            new MachineShiftOccurrenceRoster(machine, line, day,
                new MachineShiftOccurrenceRosterRevision(1),
                [new MachineShiftOccurrenceOwnership(machine, line, shift, day)])), CancellationToken.None);
        var emptyMachine = MachineId.New();
        await store.CommitAsync(new MachineShiftOccurrenceRosterCommit(null,
            new MachineShiftOccurrenceRoster(emptyMachine, line, day,
                new MachineShiftOccurrenceRosterRevision(1), [])), CancellationToken.None);
        var requests = new List<(MachineId MachineId, ProductionDayId ProductionDayId)> { (machine, day) };
        for (var index = 0; index < 127; index++)
        {
            requests.Add((MachineId.New(), day));
        }
        requests.Add((emptyMachine, day));
        requests.Add((machine, day));
        var actual = await store.ReadManyAsync(requests, CancellationToken.None);
        Assert.Equal(requests.Count, actual.Count);
        for (var index = 0; index < requests.Count; index++)
        {
            var expected = await store.ReadAsync(requests[index].MachineId,
                requests[index].ProductionDayId, CancellationToken.None);
            if (expected is null)
            {
                Assert.Null(actual[index]);
                continue;
            }
            var roster = Assert.IsType<MachineShiftOccurrenceRoster>(actual[index]);
            Assert.Equal(expected.MachineId, roster.MachineId);
            Assert.Equal(expected.ProductionDayId, roster.ProductionDayId);
            Assert.Equal(expected.ProductionLineId, roster.ProductionLineId);
            Assert.Equal(expected.Revision, roster.Revision);
            Assert.Equal(expected.Occurrences.Select(x => x.ShiftOccurrenceId),
                roster.Occurrences.Select(x => x.ShiftOccurrenceId));
        }
        Assert.Single(Assert.IsType<MachineShiftOccurrenceRoster>(actual[0]).Occurrences);
        Assert.Empty(Assert.IsType<MachineShiftOccurrenceRoster>(actual[128]).Occurrences);
    }

    [Fact]
    public async Task EmptyAndPreCancelledRequestsAreHandled()
    {
        var store = new SqlServerMachineShiftOccurrenceRosterStore(_fixture.ConnectionString);
        Assert.Empty(await store.ReadManyAsync([], CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await store.ReadManyAsync([], cancellation.Token));
    }
    [Fact]
    public async Task BatchCommandCountScalesWithDistinctIdentities()
    {
        using var counter = new CompletionAuthoritySqlCounter(_fixture.ConnectionString);
        var store = new SqlServerMachineShiftOccurrenceRosterStore(counter.ConnectionString);
        var day = new ProductionDayId(new SiteId("BATCH-COUNT"), new DateOnly(2026, 9, 21));
        var requests = Enumerable.Range(0, 129).Select(_ => (MachineId.New(), day)).ToArray();
        Assert.Empty(await store.ReadManyAsync([], CancellationToken.None));
        Assert.Empty(counter.Executions);
        foreach (var count in new[] { 1, 30, 100, 128, 129 })
        {
            var before = counter.Executions.Length;
            var selection = requests.Take(count).Append(requests[0]).ToArray();
            var results = await store.ReadManyAsync(selection, CancellationToken.None);
            Assert.Equal(selection.Length, results.Count);
            Assert.All(results, result => Assert.Null(result));
            Assert.Equal((count + 127) / 128, counter.Executions.Length - before);
        }
        Assert.Null(counter.ListenerError);
        Assert.Equal(0, counter.PendingCount);
        Assert.All(counter.Executions, execution => Assert.False(execution.Failed));
    }
}
