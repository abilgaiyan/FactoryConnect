using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerSupervisorCurrentCycleIntegrationTests
{
    [Fact]
    public async Task CurrentCyclesAndReviewsRespectRevisionAndTimeCut()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var machine = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var other = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(8);
        await using var command = new SqlCommand("""
            INSERT dbo.SupervisorShiftIdealCycle
                (CycleRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId,
                 ShiftStartsAtUtc, ShiftEndsAtUtc, RevisionNumber, IdealCycleSeconds,
                 ProductionOrder, PartNumber, Operation, RevisionReason, EnteredBy, RecordedAtUtc)
            VALUES (@first, @machine, N'assignment', N'shift', @start, @end,
                    1, 60, N'WO-1', N'GEAR', N'OP-10', NULL, N'supervisor', @start),
                   (@second, @machine, N'assignment', N'shift', @start, @end,
                    2, 70, N'WO-1', N'GEAR', N'OP-10', N'correction', N'supervisor', @end),
                   (@other, @machine, N'assignment', N'shift', @start, @end,
                    1, 80, N'WO-2', N'GEAR', N'OP-10', NULL, N'supervisor', @start);
            """, connection);
        command.Parameters.Add("@machine", System.Data.SqlDbType.UniqueIdentifier).Value = machine;
        command.Parameters.Add("@first", System.Data.SqlDbType.UniqueIdentifier).Value = first;
        command.Parameters.Add("@second", System.Data.SqlDbType.UniqueIdentifier).Value = second;
        command.Parameters.Add("@other", System.Data.SqlDbType.UniqueIdentifier).Value = other;
        command.Parameters.Add("@start", System.Data.SqlDbType.DateTimeOffset).Value = start;
        command.Parameters.Add("@end", System.Data.SqlDbType.DateTimeOffset).Value = end;
        await command.ExecuteNonQueryAsync();
        var cycles = new SqlServerSupervisorShiftIdealCycleStore(database.ConnectionString);
        var reviews = new SqlServerSupervisorCycleReviewStore(database.ConnectionString);
        Assert.True(await reviews.AppendAsync(new SupervisorCycleReview(Guid.NewGuid(), first,
            SupervisorCycleReviewDecision.Accepted, "reviewer", start.AddHours(1))));
        Assert.True(await reviews.AppendAsync(new SupervisorCycleReview(Guid.NewGuid(), second,
            SupervisorCycleReviewDecision.Rejected, "reviewer", end.AddHours(1))));
        Assert.Equal(3, (await cycles.ListAsync(machine, "assignment", start, end)).Count);
        var early = await cycles.ListApplicableAsync(machine, "assignment", start, end, "shift", start);
        Assert.Equal(2, early.Count);
        Assert.Contains(early, c => c.CycleRevisionId == first);
        Assert.DoesNotContain(early, c => c.CycleRevisionId == second);
        var current = await cycles.ListApplicableAsync(machine, "assignment", start, end, "shift", end);
        Assert.Equal(2, current.Count);
        Assert.Contains(current, c => c.CycleRevisionId == second);
        Assert.DoesNotContain(current, c => c.CycleRevisionId == first);
        Assert.Empty(await cycles.ListApplicableAsync(machine, "assignment", start, end, "SHIFT", end));
        Assert.Empty(await reviews.ReadReviewedCycleIdsAsync(current.Select(c => c.CycleRevisionId).ToArray(), end));
        var ids = new[] { second }.Concat(Enumerable.Range(0, 512).Select(_ => Guid.NewGuid()))
            .Append(first).Append(second).ToArray();
        var reviewed = await reviews.ReadReviewedCycleIdsAsync(ids, end.AddHours(1));
        Assert.Equal(2, reviewed.Count);
        Assert.Contains(first, reviewed);
        Assert.Contains(second, reviewed);
        Assert.Empty(await reviews.ReadReviewedCycleIdsAsync(Array.Empty<Guid>(), end));
    }
}
