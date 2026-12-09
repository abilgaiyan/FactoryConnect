using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerSupervisorShiftTargetIntegrationTests
{
    [Fact]
    public async Task CurrentTargetPreservesAsOfAndExactScope()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var machine = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(8);
        await using var command = new SqlCommand("""
            INSERT dbo.SupervisorShiftTarget
                (TargetRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId,
                 ShiftStartsAtUtc, ShiftEndsAtUtc, RevisionNumber, TargetQuantity,
                 QuantityUnit, RevisionReason, EnteredBy, RecordedAtUtc)
            VALUES (NEWID(), @machine, N'assignment', N'shift', @start, @end,
                    1, 100, N'pieces', NULL, N'supervisor', @start),
                   (NEWID(), @machine, N'assignment', N'shift', @start, @end,
                    2, 120, N'pieces', N'correction', N'supervisor', @end);
            """, connection);
        command.Parameters.Add("@machine", System.Data.SqlDbType.UniqueIdentifier).Value = machine;
        command.Parameters.Add("@start", System.Data.SqlDbType.DateTimeOffset).Value = start;
        command.Parameters.Add("@end", System.Data.SqlDbType.DateTimeOffset).Value = end;
        await command.ExecuteNonQueryAsync();
        var store = new SqlServerSupervisorShiftTargetStore(database.ConnectionString);
        var history = await store.ListAsync(machine, "assignment", start, end);
        Assert.Equal(2, history.Count);
        Assert.Equal(history[0], await store.ReadCurrentAsync(machine, "assignment", start, end, "shift", start));
        Assert.Equal(history[1], await store.ReadCurrentAsync(machine, "assignment", start, end, "shift", end));
        Assert.Null(await store.ReadCurrentAsync(machine, "assignment", start, end, "shift", start.AddTicks(-1)));
        Assert.Null(await store.ReadCurrentAsync(machine, "assignment", start, end, "SHIFT", end));
        Assert.Null(await store.ReadCurrentAsync(machine, "assignment", start, end, "shift ", end));
        Assert.Null(await store.ReadCurrentAsync(machine, "ASSIGNMENT", start, end, "shift", end));
        Assert.Null(await store.ReadCurrentAsync(Guid.NewGuid(), "assignment", start, end, "shift", end));
    }
}
