using System.Data;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class PlanningScheduleStoreIntegrationTests
{
    [Fact]
    public async Task RevisionsRoundTripWithoutReplacingHistoryOrLeakingOtherSites()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using (var transaction = connection.BeginTransaction())
        {
            foreach (var migration in SqlMigrationCatalog.Load().Migrations)
                await SqlServerMigrationExecutor.ExecuteAsync(connection, transaction, migration, CancellationToken.None);
            await transaction.CommitAsync();
        }

        var company = Guid.NewGuid();
        var site = Guid.NewGuid();
        var otherSite = Guid.NewGuid();
        var actor = Guid.NewGuid();
        await using (var seed = connection.CreateCommand())
        {
            seed.CommandText = """
                INSERT dbo.OrganizationCompany (CompanyId, Code, DisplayName, IsActive)
                VALUES (@company, N'TEST', N'Test company', 1);
                INSERT dbo.OrganizationSite (SiteId, CompanyId, Code, DisplayName, IsActive)
                VALUES (@site, @company, N'A', N'Site A', 1),
                       (@other, @company, N'B', N'Site B', 1);
                INSERT dbo.LocalUser (UserId, Username, PasswordSalt, PasswordHash, Iterations, RoleName, IsActive)
                VALUES (@actor, N'planning-test', CONVERT(binary(32), 0x01),
                        CONVERT(binary(32), 0x02), 100000, N'Administrator', 1);
                """;
            seed.Parameters.Add("@company", SqlDbType.UniqueIdentifier).Value = company;
            seed.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = site;
            seed.Parameters.Add("@other", SqlDbType.UniqueIdentifier).Value = otherSite;
            seed.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
            await seed.ExecuteNonQueryAsync();
        }

        var store = new SqlServerPlanningScheduleStore(database.ConnectionString);
        var date = new DateOnly(2027, 1, 1);
        var original = await store.CreateAsync(site, date,
            [new("Night", new(22, 0), new(6, 0), [new(new(23, 45), new(0, 15))])],
            actor, CancellationToken.None);
        var successor = await store.CreateAsync(site, date.AddDays(1),
            [new("Day", new(6, 0), new(14, 0), [])], actor, CancellationToken.None);
        var foreign = await store.CreateAsync(otherSite, date,
            [new("Other", new(8, 0), new(16, 0), [])], actor, CancellationToken.None);

        var reopened = new SqlServerPlanningScheduleStore(database.ConnectionString);
        var first = Assert.Single(await reopened.ListAsync(site, 0, 1, CancellationToken.None));
        var second = Assert.Single(await reopened.ListAsync(site, 1, 1, CancellationToken.None));
        Assert.Equal(successor.RevisionId, first.RevisionId);
        Assert.Equal(original.RevisionId, second.RevisionId);
        Assert.Equal(site, second.SiteId);
        Assert.Equal(actor, second.CreatedByUserId);
        Assert.Equal(date, second.EffectiveFrom);
        Assert.Equal(original.CreatedAtUtc, second.CreatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, second.CreatedAtUtc.Kind);
        var shift = Assert.Single(second.Shifts);
        Assert.Equal("Night", shift.Name);
        Assert.Equal(new TimeOnly(22, 0), shift.Start);
        Assert.Equal(new TimeOnly(6, 0), shift.End);
        Assert.Equal(new PlanningBreakWindow(new(23, 45), new(0, 15)), Assert.Single(shift.Breaks));
        Assert.Empty(await reopened.ListAsync(site, 2, 1, CancellationToken.None));
        Assert.Equal(foreign.RevisionId,
            Assert.Single(await reopened.ListAsync(otherSite, 0, 100, CancellationToken.None)).RevisionId);

        await Assert.ThrowsAsync<ArgumentException>(() => reopened.CreateAsync(site, date,
            [new("Invalid", new(6, 0), new(6, 0), [])], actor, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => reopened.CreateAsync(Guid.NewGuid(), date,
            [new("Day", new(6, 0), new(14, 0), [])], actor, CancellationToken.None));
        await Assert.ThrowsAsync<SqlException>(() => reopened.CreateAsync(site, date,
            [new("Day", new(6, 0), new(14, 0), [])], Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => reopened.CreateAsync(site, date,
            [new PlanningShiftDefinition("Day", new(6, 0), new(14, 0), []) { MachineId = Guid.NewGuid() }],
            actor, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => reopened.CreateAsync(site, date,
            [new PlanningShiftDefinition("Day", new(6, 0), new(14, 0), []) { ProductionLineId = Guid.NewGuid() }],
            actor, CancellationToken.None));
        Assert.Equal(2, (await reopened.ListAsync(site, 0, 100, CancellationToken.None)).Count);
    }
}
