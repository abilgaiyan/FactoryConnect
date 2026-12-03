using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerQuantityAdmissionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OverlappingQuantityIsRejectedAndIndependentShiftIsAllowed(bool supervisorFirst)
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var machine = new MachineId(Guid.NewGuid());
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var supervisor = "supervisor-publication:" + Guid.NewGuid().ToString("D");
        var first = Create(machine, start, supervisorFirst ? supervisor : "cnc:1");
        var conflict = Create(machine, start, supervisorFirst ? "cnc:1" : supervisor);
        await Append(first);
        await Append(first);
        await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SqlServerMetricInputTransactionWriter.AppendAsync(connection, transaction, conflict, CancellationToken.None));
            Assert.Contains("admission held", error.Message);
            await transaction.RollbackAsync();
        }
        await using (var count = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.MetricInputFact", connection))
            Assert.Equal(1L, (long)(await count.ExecuteScalarAsync())!);
        await Append(Create(machine, start.AddHours(8), supervisorFirst ? "cnc:2" : supervisor));
        await using (var count = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.MetricInputFact", connection))
            Assert.Equal(2L, (long)(await count.ExecuteScalarAsync())!);

        async Task Append(DurableMetricInputAppend append)
        {
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable);
            await SqlServerMetricInputTransactionWriter.AppendAsync(connection, transaction, append, CancellationToken.None);
            await transaction.CommitAsync();
        }
    }

    [Fact]
    public async Task ConcurrentConflictingSourcesCannotBothCommit()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var setup = new SqlConnection(database.ConnectionString);
        await setup.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            setup, TimeSpan.FromMinutes(2), CancellationToken.None);
        var machine = new MachineId(Guid.NewGuid());
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var supervisor = Create(machine, start, "supervisor-publication:" + Guid.NewGuid().ToString("D"));
        var cnc = Create(machine, start, "cnc:1");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Attempt(supervisor);
        var second = Attempt(cnc);
        gate.SetResult(true);
        var outcomes = await Task.WhenAll(first, second);
        Assert.Single(outcomes, static accepted => accepted);
        await using var count = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.MetricInputFact", setup);
        Assert.Equal(1L, (long)(await count.ExecuteScalarAsync(timeout.Token))!);

        async Task<bool> Attempt(DurableMetricInputAppend append)
        {
            await using var connection = new SqlConnection(database.ConnectionString);
            await connection.OpenAsync(timeout.Token);
            await gate.Task.WaitAsync(timeout.Token);
            // A serializable deadlock victim may retry; it must then observe the winner.
            for (var attempt = 0; ; attempt++)
            {
                await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
                    IsolationLevel.Serializable, timeout.Token);
                try
                {
                    await SqlServerMetricInputTransactionWriter.AppendAsync(
                        connection, transaction, append, timeout.Token);
                    await transaction.CommitAsync(timeout.Token);
                    return true;
                }
                catch (SqlException exception) when (exception.Number == 1205 && attempt < 2)
                {
                    // SQL Server has already rolled back the victim transaction.
                }
                catch (InvalidOperationException exception) when (
                    exception.Message.Contains("admission held", StringComparison.Ordinal))
                {
                    await transaction.RollbackAsync(timeout.Token);
                    return false;
                }
            }
        }
    }

    [Fact]
    public async Task ConflictingBatchRollsBackEarlierFactAndPreservesCheckpoint()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var machine = new MachineId(Guid.NewGuid());
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var store = new SqlServerProductionContextProcessingStore(database.ConnectionString);
        var cncProcessor = new ObservationProcessorId("cnc");
        var cncStream = new ObservationStreamId(machine, "cnc");
        var supervisorProcessor = new ObservationProcessorId("supervisor");
        var supervisorStream = new ObservationStreamId(machine, "supervisor");
        var cnc = new ObservationProcessingCheckpoint(cncProcessor, cncStream, new ObservationPosition(1));
        var previous = new ObservationProcessingCheckpoint(supervisorProcessor, supervisorStream, new ObservationPosition(1));
        var next = new ObservationProcessingCheckpoint(supervisorProcessor, supervisorStream, new ObservationPosition(3));
        await store.CommitAsync(Batch(null, cnc, Create(machine, start.AddHours(16), "cnc:1")), CancellationToken.None);
        await store.CommitAsync(Batch(null, previous, Create(machine, start, "supervisor-publication:" + Guid.NewGuid().ToString("D"))), CancellationToken.None);
        var independent = Create(machine, start.AddHours(8), "supervisor-publication:" + Guid.NewGuid().ToString("D"));
        var conflict = Create(machine, start.AddHours(16), "supervisor-publication:" + Guid.NewGuid().ToString("D"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.CommitAsync(Batch(previous, next, independent, conflict), CancellationToken.None));
        Assert.Contains("admission held", error.Message);
        Assert.Equal(previous, await store.ReadCheckpointAsync(supervisorProcessor, supervisorStream, CancellationToken.None));
        Assert.Equal(cnc, await store.ReadCheckpointAsync(cncProcessor, cncStream, CancellationToken.None));
        await using (var count = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.MetricInputFact", connection))
            Assert.Equal(2L, (long)(await count.ExecuteScalarAsync())!);
        await store.CommitAsync(Batch(previous, next, independent), CancellationToken.None);
        Assert.Equal(next, await store.ReadCheckpointAsync(supervisorProcessor, supervisorStream, CancellationToken.None));
        await using (var count = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.MetricInputFact", connection))
            Assert.Equal(3L, (long)(await count.ExecuteScalarAsync())!);

        static ProductionContextProcessingCommit Batch(
            ObservationProcessingCheckpoint? expected, ObservationProcessingCheckpoint next,
            params DurableMetricInputAppend[] inputs) => new()
        {
            ExpectedCheckpoint = expected,
            NextCheckpoint = next,
            MetricInputs = inputs,
            MetricFacts = inputs.Select(static input => input.Fact).ToArray(),
        };
    }

    private static DurableMetricInputAppend Create(MachineId machine, DateTimeOffset start, string source)
    {
        var site = new SiteId("site");
        var shift = new ShiftId("shift");
        var assignment = new ShiftScheduleAssignmentId("assignment");
        return new DurableMetricInputAppend(MetricInputStreamId.ForMachine(machine),
            new DurableMetricInputFact
            {
                Id = new MetricInputFactId(Guid.NewGuid().ToString("D")),
                Key = MetricInputFactKeys.PartCountIncrement,
                Value = 12,
                Unit = "pieces",
                StartsAtUtc = start,
                EndsAtUtc = start.AddTicks(1),
                CompanyId = new CompanyId("company"),
                SiteId = site,
                MachineId = machine,
                ShiftId = shift,
                ShiftScheduleAssignmentId = assignment,
                SourceQuantityEvidenceId = new ProductionQuantityEvidenceId(source),
            },
            new ShiftOccurrenceId(site, assignment, shift, start, start.AddHours(8)),
            new ProductionDayId(site, DateOnly.FromDateTime(start.UtcDateTime)));
    }
}
