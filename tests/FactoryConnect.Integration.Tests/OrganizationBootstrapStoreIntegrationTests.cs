using System.Data;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class OrganizationBootstrapStoreIntegrationTests
{
    [Fact]
    public async Task ImportPreservesExistingMastersAndRollsBackConflictingHierarchy()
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

        var actor = Guid.NewGuid();
        await using (var seed = connection.CreateCommand())
        {
            seed.CommandText = """
                INSERT dbo.LocalUser (UserId, Username, PasswordSalt, PasswordHash, Iterations, RoleName, IsActive)
                VALUES (@actor, N'organization-bootstrap-test', CONVERT(binary(32), 0x01),
                    CONVERT(binary(32), 0x02), 100000, N'Administrator', 1);
                """;
            seed.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
            await seed.ExecuteNonQueryAsync();
        }

        var company = new OrganizationBootstrapNode(Guid.NewGuid(), null, "C1", "Company", true);
        var site = new OrganizationBootstrapNode(Guid.NewGuid(), company.Id, "S1", "Site", true);
        var department = new OrganizationBootstrapNode(Guid.NewGuid(), site.Id, "D1", "Department", true);
        var line = new OrganizationBootstrapNode(Guid.NewGuid(), department.Id, "L1", "Line", true);
        var machine = new OrganizationBootstrapNode(Guid.NewGuid(), line.Id, "M1", "Machine", false);
        var input = new OrganizationBootstrapInput([company], [site], [department], [line], [machine]);
        var store = new SqlServerOrganizationBootstrapStore(database.ConnectionString);
        await Assert.ThrowsAsync<ArgumentException>(() => store.ImportAsync(input, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(1, await store.ImportAsync(input with
        {
            Sites = [], Departments = [], ProductionLines = [], Machines = []
        }, actor, CancellationToken.None));
        Assert.Equal(4, await store.ImportAsync(input, actor, CancellationToken.None));
        Assert.Equal(0, await store.ImportAsync(input, actor, CancellationToken.None));

        var newSite = site with { Id = Guid.NewGuid(), Code = "S2" };
        var conflicting = input with
        {
            Sites = [site, newSite],
            Machines = [machine with { DisplayName = "Conflicting name" }]
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportAsync(conflicting, actor, CancellationToken.None));

        var duplicateCode = input with
        {
            Sites = [site, newSite],
            Machines = [machine with { Id = Guid.NewGuid() }]
        };
        await Assert.ThrowsAsync<SqlException>(() => store.ImportAsync(duplicateCode, actor, CancellationToken.None));

        await using var verify = connection.CreateCommand();
        verify.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM dbo.OrganizationCompany WHERE CompanyId=@company),
                (SELECT COUNT(*) FROM dbo.OrganizationSite WHERE CompanyId=@company),
                (SELECT COUNT(*) FROM dbo.OrganizationDepartment WHERE DepartmentId=@department AND SiteId=@site),
                (SELECT COUNT(*) FROM dbo.OrganizationProductionLine WHERE ProductionLineId=@line AND DepartmentId=@department),
                (SELECT COUNT(*) FROM dbo.OrganizationMachine WHERE MachineId=@machine AND ProductionLineId=@line AND IsActive=0 AND DisplayName=N'Machine'),
                (SELECT COUNT(*) FROM dbo.OrganizationAudit WHERE ActorUserId=@actor AND ActionCode=N'Create');
            """;
        verify.Parameters.Add("@company", SqlDbType.UniqueIdentifier).Value = company.Id;
        verify.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = site.Id;
        verify.Parameters.Add("@department", SqlDbType.UniqueIdentifier).Value = department.Id;
        verify.Parameters.Add("@line", SqlDbType.UniqueIdentifier).Value = line.Id;
        verify.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine.Id;
        verify.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
        await using var reader = await verify.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        for (var i = 0; i < 5; i++)
            Assert.Equal(1, reader.GetInt32(i));
        Assert.Equal(5, reader.GetInt32(5));
    }
}
