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
