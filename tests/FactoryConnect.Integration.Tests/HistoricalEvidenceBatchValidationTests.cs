using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Xunit;

namespace FactoryConnect.Integration.Tests;

public sealed class HistoricalEvidenceBatchValidationTests
{
    private const string InvalidConnection =
        "UnsupportedConnectionKeyword=must-not-open";

    private static readonly DateTimeOffset Start =
        new(2026, 10, 17, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RosterBatchValidatesBeforeConnection()
    {
        var store = new SqlServerMachineShiftOccurrenceRosterStore(
            InvalidConnection);

        var day = new ProductionDayId(
            new SiteId("VALIDATION-SITE"),
            new DateOnly(2026, 10, 17));

        Assert.Empty(await store.ReadManyAsync(
            [], CancellationToken.None));

        await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await store.ReadManyAsync(
                null!, CancellationToken.None));

        var invalidMachine = await Assert.ThrowsAsync<ArgumentException>(
            async () => await store.ReadManyAsync(
                [(default(MachineId), day)],
                CancellationToken.None));

        Assert.Contains("Machine ID is required", invalidMachine.Message);

        await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await store.ReadManyAsync(
                [(MachineId.New(), null!)],
                CancellationToken.None));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await store.ReadManyAsync(
                [(MachineId.New(), day)],
                cancellation.Token));
    }

    [Fact]
    public async Task TargetBatchValidatesBeforeConnection()
    {
        var store = new SqlServerSupervisorShiftTargetStore(
            InvalidConnection);

        var machine = Guid.NewGuid();
        var end = Start.AddHours(8);

        Assert.Empty(await store.ListManyAsync([]));

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.ListManyAsync(null!));

        var invalid = new[]
        {
            (Guid.Empty, "assignment", Start, end),
            (machine, "", Start, end),
            (machine, new string('a', 201), Start, end),
            (machine, "assignment", Start, Start),
            (machine, "assignment", Start, Start.AddHours(-1)),
            (machine, "assignment",
                Start.ToOffset(TimeSpan.FromHours(1)), end),
            (machine, "assignment",
                Start, end.ToOffset(TimeSpan.FromHours(1)))
        };

        foreach (var key in invalid)
        {
            var exception = await Assert.ThrowsAsync<ArgumentException>(
                () => store.ListManyAsync([key]));

            Assert.Equal(
                "Invalid exact shift occurrence.",
                exception.Message);
        }

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.ListManyAsync(
                [(machine, "assignment", Start, end)],
                cancellation.Token));
    }

    [Fact]
    public async Task AcceptedBatchValidatesBeforeConnection()
    {
        var reader = new SqlServerAcceptedShiftProductionReader(
            InvalidConnection);

        var machine = Guid.NewGuid();
        var end = Start.AddHours(8);

        Assert.Empty(await reader.ReadManyAsync([]));

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => reader.ReadManyAsync(null!));

        var invalid = new[]
        {
            (Guid.Empty, "assignment", "shift", Start, end),
            (machine, "", "shift", Start, end),
            (machine, "assignment", "", Start, end),
            (machine, new string('a', 201), "shift", Start, end),
            (machine, "assignment", new string('s', 201), Start, end),
            (machine, "assignment", "shift", Start, Start),
            (machine, "assignment", "shift", Start, Start.AddHours(-1)),
            (machine, "assignment", "shift",
                Start.ToOffset(TimeSpan.FromHours(1)), end),
            (machine, "assignment", "shift",
                Start, end.ToOffset(TimeSpan.FromHours(1)))
        };

        foreach (var key in invalid)
        {
            var exception = await Assert.ThrowsAsync<ArgumentException>(
                () => reader.ReadManyAsync([key]));

            Assert.Equal(
                "Invalid exact shift occurrence.",
                exception.Message);
        }

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadManyAsync(
                [(machine, "assignment", "shift", Start, end)],
                cancellation.Token));
    }
}
