using System.Data;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerAcceptedProductionBatchBoundaryTests
{
    private static readonly DateTimeOffset Start =
        new(2026, 9, 22, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PopulatedBatchPreservesEvidenceAndBoundsCommands()
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using var connection =
            new SqlConnection(database.ConnectionString);

        await connection.OpenAsync();

        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);

        var machines = Enumerable.Range(0, 129)
            .Select(_ => Guid.NewGuid())
            .ToArray();

        var publications = Enumerable.Range(0, 129)
            .Select(_ => Guid.NewGuid())
            .ToArray();

        for (var i = 0; i < machines.Length; i++)
        {
            await SeedAsync(
                connection, publications[i], machines[i], i);
        }

        using var counter =
            new CompletionAuthoritySqlCounter(database.ConnectionString);

        var store =
            new SqlServerAcceptedShiftProductionReader(
                counter.ConnectionString);

        var requests = machines
            .Select(machine =>
                (machine, "assignment", "shift", Start, Start.AddHours(8)))
            .ToArray();

        var expected = new AcceptedShiftProductionRead?[requests.Length];

        for (var i = 0; i < requests.Length; i++)
        {
            expected[i] = await store.ReadAsync(
                machines[i], "assignment", "shift",
                Start, Start.AddHours(8));

            Assert.NotNull(expected[i]);
            Assert.Equal(publications[i], expected[i]!.PublicationId);
            Assert.Equal((long)i, expected[i]!.AcceptedProducedQuantity);
        }

        Assert.Equal(129, counter.Executions.Length);

        foreach (var count in new[] { 1, 10, 30, 66, 100, 128, 129 })
        {
            var before = counter.Executions.Length;

            var selection = requests.Take(count)
                .Append(requests[0])
                .ToArray();

            var actual = await store.ReadManyAsync(selection);

            var expectedSelection = expected.Take(count)
                .Append(expected[0])
                .ToArray();

            Assert.Equal(expectedSelection, actual.ToArray());

            Assert.Equal(
                (count + 127) / 128,
                counter.Executions.Length - before);
        }

        Assert.Null(counter.ListenerError);
        Assert.Equal(0, counter.PendingCount);

        Assert.All(
            counter.Executions,
            execution => Assert.False(execution.Failed));

        await using var verify = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.SupervisorAcceptedShiftProduction",
            connection);

        Assert.Equal(129L, (long)(await verify.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task InvalidPersistedPublicationFailsClosed()
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using var connection =
            new SqlConnection(database.ConnectionString);

        await connection.OpenAsync();

        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);

        var validMachine = Guid.NewGuid();
        var invalidMachine = Guid.NewGuid();
        var validPublication = Guid.NewGuid();

        await SeedAsync(
            connection, validPublication, validMachine, 125);

        // SQL permits an empty uniqueidentifier.
        // The reader must reject it.
        await SeedAsync(
            connection, Guid.Empty, invalidMachine, 25);

        var store =
            new SqlServerAcceptedShiftProductionReader(
                database.ConnectionString);

        var valid = await store.ReadAsync(
            validMachine, "assignment", "shift",
            Start, Start.AddHours(8));

        Assert.NotNull(valid);
        Assert.Equal(validPublication, valid.PublicationId);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.ReadAsync(
                invalidMachine, "assignment", "shift",
                Start, Start.AddHours(8)));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.ReadManyAsync(
            [
                (validMachine, "assignment", "shift",
                    Start, Start.AddHours(8)),
                (invalidMachine, "assignment", "shift",
                    Start, Start.AddHours(8))
            ]));

        var unaffected = await store.ReadManyAsync(
        [
            (validMachine, "assignment", "shift",
                Start, Start.AddHours(8))
        ]);

        Assert.Equal(valid, Assert.Single(unaffected));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlockedReadPropagatesCancellation(bool batch)
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using var connection =
            new SqlConnection(database.ConnectionString);

        await connection.OpenAsync();

        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);

        var machine = Guid.NewGuid();
        var publication = Guid.NewGuid();

        await SeedAsync(connection, publication, machine, 125);

        await using var transaction = connection.BeginTransaction();

        await using var blocker = new SqlCommand("""
            SELECT COUNT_BIG(*)
            FROM dbo.SupervisorAcceptedShiftProduction
                WITH (TABLOCKX, HOLDLOCK);
            """, connection, transaction);

        Assert.Equal(1L, (long)(await blocker.ExecuteScalarAsync())!);

        var store =
            new SqlServerAcceptedShiftProductionReader(
                database.ConnectionString);

        using var cancellation = new CancellationTokenSource();

        Task readTask = batch
            ? store.ReadManyAsync(
                [(machine, "assignment", "shift",
                    Start, Start.AddHours(8))],
                cancellation.Token)
            : store.ReadAsync(
                machine, "assignment", "shift",
                Start, Start.AddHours(8),
                cancellation.Token);

        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250));

            Assert.False(readTask.IsCompleted);

            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => readTask.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            cancellation.Cancel();
            await transaction.RollbackAsync();
        }

        var recovered = await store.ReadAsync(
            machine, "assignment", "shift",
            Start, Start.AddHours(8));

        Assert.NotNull(recovered);
        Assert.Equal(publication, recovered.PublicationId);
        Assert.Equal(125L, recovered.AcceptedProducedQuantity);
    }

    private static async Task SeedAsync(
        SqlConnection connection,
        Guid publication,
        Guid machine,
        long quantity)
    {
        await using var command = new SqlCommand("""
            INSERT dbo.SupervisorAcceptedShiftProduction
                (PublicationId, MachineId,
                 ShiftScheduleAssignmentId, ShiftId,
                 ShiftStartsAtUtc, ShiftEndsAtUtc,
                 QuantityUnit, AcceptedProducedQuantity,
                 Coverage, AuthorityReference, PublishedAtUtc)
            VALUES
                (@publication, @machine,
                 N'assignment', N'shift',
                 @start, @end,
                 N'pieces', @quantity,
                 N'Complete', N'batch-boundary-test', @end);
            """, connection);

        command.Parameters.Add(
            "@publication", SqlDbType.UniqueIdentifier).Value = publication;

        command.Parameters.Add(
            "@machine", SqlDbType.UniqueIdentifier).Value = machine;

        command.Parameters.Add(
            "@start", SqlDbType.DateTimeOffset).Value = Start;

        command.Parameters.Add(
            "@end", SqlDbType.DateTimeOffset).Value = Start.AddHours(8);

        command.Parameters.Add(
            "@quantity", SqlDbType.BigInt).Value = quantity;

        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }
}
