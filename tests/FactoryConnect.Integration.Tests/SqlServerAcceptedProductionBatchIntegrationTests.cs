using System.Data;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerAcceptedProductionBatchIntegrationTests
{
    [Fact]
    public async Task BatchPreservesPublicationIdentityZeroAndMissingEvidence()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);

        var machineA = Guid.NewGuid();
        var machineB = Guid.NewGuid();
        var publicationA = Guid.NewGuid();
        var publicationB = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 9, 22, 6, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(8);

        await using var seed = new SqlCommand("""
            INSERT dbo.SupervisorAcceptedShiftProduction
                (PublicationId, MachineId, ShiftScheduleAssignmentId, ShiftId,
                 ShiftStartsAtUtc, ShiftEndsAtUtc, ProductionOrder, PartNumber,
                 Operation, QuantityUnit, AcceptedProducedQuantity, Coverage,
                 AuthorityReference, PublishedAtUtc)
            VALUES
                (@publicationA, @machineA, N'assignment', N'shift',
                 @start, @end, N'WO-1', N'PART-1', N'OP-10',
                 N'pieces', 125, N'Complete', N'batch-test', @end),
                (@publicationB, @machineB, N'assignment', N'shift',
                 @start, @end, NULL, NULL, NULL,
                 N'pieces', 0, N'Complete', N'batch-test', @end);
            """, connection);

        seed.Parameters.Add("@publicationA", SqlDbType.UniqueIdentifier).Value = publicationA;
        seed.Parameters.Add("@publicationB", SqlDbType.UniqueIdentifier).Value = publicationB;
        seed.Parameters.Add("@machineA", SqlDbType.UniqueIdentifier).Value = machineA;
        seed.Parameters.Add("@machineB", SqlDbType.UniqueIdentifier).Value = machineB;
        seed.Parameters.Add("@start", SqlDbType.DateTimeOffset).Value = start;
        seed.Parameters.Add("@end", SqlDbType.DateTimeOffset).Value = end;
        await seed.ExecuteNonQueryAsync();

        var store = new SqlServerAcceptedShiftProductionReader(database.ConnectionString);

        var expectedA = await store.ReadAsync(
            machineA, "assignment", "shift", start, end);
        var expectedB = await store.ReadAsync(
            machineB, "assignment", "shift", start, end);

        Assert.NotNull(expectedA);
        Assert.NotNull(expectedB);
        Assert.Equal(publicationA, expectedA.PublicationId);
        Assert.Equal(publicationB, expectedB.PublicationId);
        Assert.Equal(125L, expectedA.AcceptedProducedQuantity);
        Assert.Equal(0L, expectedB.AcceptedProducedQuantity);
        Assert.Equal("WO-1", expectedA.ProductionOrder);
        Assert.Equal("PART-1", expectedA.PartNumber);
        Assert.Equal("OP-10", expectedA.Operation);
        Assert.Null(expectedB.ProductionOrder);
        Assert.Null(expectedB.PartNumber);
        Assert.Null(expectedB.Operation);

        var requests = Enumerable.Range(0, 127)
            .Select(_ => (Guid.NewGuid(), "assignment", "shift", start, end))
            .Append((machineA, "assignment", "shift", start, end))
            .Append((machineB, "assignment", "shift", start, end))
            .Append((machineA, "assignment", "shift", start, end))
            .ToArray();

        var actual = await store.ReadManyAsync(requests);

        Assert.Equal(requests.Length, actual.Count);
        Assert.All(actual.Take(127), item => Assert.Null(item));
        Assert.Equal(expectedA, actual[127]);
        Assert.Equal(expectedB, actual[128]);
        Assert.Equal(expectedA, actual[129]);

        var reversed = await store.ReadManyAsync(requests.Reverse().ToArray());
        Assert.Equal(actual.Reverse().ToArray(), reversed.ToArray());

        var mismatches = await store.ReadManyAsync(
        [
            (machineA, "other-assignment", "shift", start, end),
            (machineA, "assignment", "other-shift", start, end),
            (machineA, "assignment", "shift", start.AddMinutes(1), end),
            (machineA, "assignment", "shift", start, end.AddMinutes(1))
        ]);

        Assert.Equal(4, mismatches.Count);

        var exactIdentityMismatches = await store.ReadManyAsync(
        [
            (machineA, "Assignment", "shift", start, end),
            (machineA, "assignment ", "shift", start, end),
            (machineA, "assignment", "Shift", start, end),
            (machineA, "assignment", "shift ", start, end)
        ]);

        Assert.Equal(4, exactIdentityMismatches.Count);
        Assert.All(exactIdentityMismatches, item => Assert.Null(item));

        Assert.Null(await store.ReadAsync(
            machineA, "assignment ", "shift", start, end));
        Assert.Null(await store.ReadAsync(
            machineA, "assignment", "shift ", start, end));

        Assert.Equal(expectedA, await store.ReadAsync(
            machineA, "assignment", "shift", start, end));
        Assert.All(mismatches, item => Assert.Null(item));

        await using var count = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.SupervisorAcceptedShiftProduction",
            connection);

        Assert.Equal(2L, (long)(await count.ExecuteScalarAsync())!);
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
        var store = new SqlServerAcceptedShiftProductionReader(counter.ConnectionString);
        var start = new DateTimeOffset(2026, 9, 22, 6, 0, 0, TimeSpan.Zero);

        var requests = Enumerable.Range(0, 129)
            .Select(_ => (Guid.NewGuid(), "assignment", "shift", start, start.AddHours(8)))
            .ToArray();

        Assert.Empty(await store.ReadManyAsync([]));
        Assert.Empty(counter.Executions);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.ReadManyAsync(requests, cancellation.Token));

        Assert.Empty(counter.Executions);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.ReadManyAsync(
            [
                requests[0],
                (Guid.Empty, "assignment", "shift", start, start.AddHours(8))
            ]));

        Assert.Empty(counter.Executions);

        foreach (var count in new[] { 1, 10, 30, 66, 100, 128, 129 })
        {
            var before = counter.Executions.Length;
            var selection = requests.Take(count).Append(requests[0]).ToArray();
            var actual = await store.ReadManyAsync(selection);

            Assert.Equal(selection.Length, actual.Count);
            Assert.All(actual, item => Assert.Null(item));
            Assert.Equal((count + 127) / 128, counter.Executions.Length - before);
        }

        Assert.Null(counter.ListenerError);
        Assert.Equal(0, counter.PendingCount);
        Assert.All(counter.Executions, execution => Assert.False(execution.Failed));
    }
}
