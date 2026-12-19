using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerSupervisorShiftTargetBatchIntegrationTests
{
    [Fact]
    public async Task BatchPreservesAllRevisionsAndExactRequestAlignment()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var machine = MachineId.New();
        var day = new ProductionDayId(new SiteId("TARGET-BATCH"), new DateOnly(2026, 9, 22));
        var line = new ProductionLineId("TARGET-BATCH-LINE");
        var assignment = new ShiftScheduleAssignmentId("TARGET-BATCH-ASSIGN");
        var shift = new ShiftId("TARGET-BATCH-SHIFT");
        var start = new DateTimeOffset(2026, 9, 22, 6, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(8);
        var occurrence = new ShiftOccurrenceId(day.SiteId, assignment, shift, start, end);
        var roster = new SqlServerMachineShiftOccurrenceRosterStore(database.ConnectionString);
        await roster.CommitAsync(new MachineShiftOccurrenceRosterCommit(null,
            new MachineShiftOccurrenceRoster(machine, line, day,
                new MachineShiftOccurrenceRosterRevision(1),
                [new MachineShiftOccurrenceOwnership(machine, line, occurrence, day)])),
            CancellationToken.None);
        var store = new SqlServerSupervisorShiftTargetStore(database.ConnectionString);
        var first = new SupervisorShiftTargetRevision(Guid.NewGuid(), machine.Value,
            assignment.Value, shift.Value, start, end, 1, 100m, "parts",
            null, null, null, null, "batch-test", start);
        var second = first with { TargetRevisionId = Guid.NewGuid(), RevisionNumber = 2,
            TargetQuantity = 125m, RevisionReason = "Updated plan", RecordedAtUtc = start.AddMinutes(1) };
        Assert.True(await store.AppendAsync(first, null));
        Assert.True(await store.AppendAsync(second, first.TargetRevisionId));
        var key = (machine.Value, assignment.Value, start, end);
        var requests = Enumerable.Range(0, 128)
            .Select(_ => (Guid.NewGuid(), assignment.Value, start, end))
            .Append(key).Append(key).ToArray();
        var expected = await store.ListAsync(machine.Value, assignment.Value, start, end);
        Assert.Equal(new[] { first, second }, expected.ToArray());
        var actual = await store.ListManyAsync(requests);
        Assert.Equal(requests.Length, actual.Count);
        Assert.All(actual.Take(128), revisions => Assert.Empty(revisions));
        Assert.Equal(expected.ToArray(), actual[128].ToArray());
        Assert.Equal(expected.ToArray(), actual[129].ToArray());
    }

    [Fact]
    public async Task BatchCommandCountScalesWithDistinctIdentities()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        using var counter = new CompletionAuthoritySqlCounter(database.ConnectionString);
        var store = new SqlServerSupervisorShiftTargetStore(counter.ConnectionString);
        var start = new DateTimeOffset(2026, 9, 22, 6, 0, 0, TimeSpan.Zero);
        var requests = Enumerable.Range(0, 129)
            .Select(_ => (Guid.NewGuid(), "TARGET-COUNT", start, start.AddHours(8))).ToArray();
        Assert.Empty(await store.ListManyAsync([]));
        Assert.Empty(counter.Executions);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.ListManyAsync(requests, cancellation.Token));
        Assert.Empty(counter.Executions);
        foreach (var count in new[] { 1, 30, 66, 128, 129 })
        {
            var before = counter.Executions.Length;
            var selection = requests.Take(count).Append(requests[0]).ToArray();
            var actual = await store.ListManyAsync(selection);
            Assert.Equal(selection.Length, actual.Count);
            Assert.All(actual, revisions => Assert.Empty(revisions));
            Assert.Equal((count + 127) / 128, counter.Executions.Length - before);
        }
        Assert.Null(counter.ListenerError);
        Assert.Equal(0, counter.PendingCount);
        Assert.All(counter.Executions, execution => Assert.False(execution.Failed));
    }
}
