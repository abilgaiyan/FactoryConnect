using System.Data;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class ProductionQuantityMasterStoreIntegrationTests
{
    [Fact]
    public async Task InitialCommissioningIsIndependentIdempotentAndRejectsConflicts()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        var ct = CancellationToken.None;
        await connection.OpenAsync(ct);
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(connection, TimeSpan.FromMinutes(2), ct);
        var machine = Guid.NewGuid();
        var site = Guid.NewGuid();
        var supervisorMachine = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var retry = Guid.NewGuid();
        await using var seed = new SqlCommand("""
            DECLARE @c uniqueidentifier=NEWID(), @s uniqueidentifier=@site,
                    @d uniqueidentifier=NEWID(), @l uniqueidentifier=NEWID();
            INSERT dbo.LocalUser (UserId,Username,PasswordSalt,PasswordHash,Iterations,RoleName,IsActive)
            VALUES (@actor,N'commissioner',CONVERT(binary(32),0),CONVERT(binary(32),0),100000,N'Administrator',1),
                   (@retry,N'retry',CONVERT(binary(32),0),CONVERT(binary(32),0),100000,N'Administrator',1);
            INSERT dbo.OrganizationCompany (CompanyId,Code,DisplayName,IsActive) VALUES (@c,N'C',N'Company',1);
            INSERT dbo.OrganizationSite (SiteId,CompanyId,Code,DisplayName,IsActive) VALUES (@s,@c,N'S',N'Site',1);
            INSERT dbo.OrganizationDepartment (DepartmentId,SiteId,Code,DisplayName,IsActive) VALUES (@d,@s,N'D',N'Department',1);
            INSERT dbo.OrganizationProductionLine (ProductionLineId,DepartmentId,Code,DisplayName,IsActive) VALUES (@l,@d,N'L',N'Line',1);
            INSERT dbo.OrganizationMachine (MachineId,ProductionLineId,Code,DisplayName,IsActive)
            VALUES (@machine,@l,N'M1',N'Machine 1',1), (@supervisor,@l,N'M2',N'Machine 2',0);
            """, connection);
        seed.Parameters.Add("@supervisor", SqlDbType.UniqueIdentifier).Value = supervisorMachine;
        seed.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = site;
        seed.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        seed.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
        seed.Parameters.Add("@retry", SqlDbType.UniqueIdentifier).Value = retry;
        await seed.ExecuteNonQueryAsync(ct);
        var store = new SqlServerProductionQuantityMasterStore(database.ConnectionString);
        var cnc = new ProductionQuantityMasterPayload(1, machine, ProductionQuantitySource.CncCounter, "production-quantity");
        var supervisor = new ProductionQuantityMasterPayload(1, supervisorMachine, ProductionQuantitySource.Supervisor,
            ProductionQuantityMasterPayload.SupervisorStreamKey);
        Assert.Null(await store.ReadAsync(machine, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(cnc, Guid.NewGuid(), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(cnc with { MachineId = Guid.NewGuid() }, actor, ct));
        Assert.Null(await store.ReadAsync(machine, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadRuntimeAsync(machine, ct));
        var results = await Task.WhenAll(store.ImportInitialAsync(cnc, actor, ct), store.ImportInitialAsync(cnc, actor, ct));
        Assert.Single(results, result => result);
        await using var receipt = new SqlCommand("""
            SELECT QuantityCommissionedByUserId, QuantityCommissionedAtUtc
            FROM dbo.OrganizationMachine WHERE MachineId=@machine;
            """, connection);
        receipt.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        DateTime originalTime;
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.Equal(actor, reader.GetGuid(0));
            originalTime = reader.GetDateTime(1);
        }
        Assert.False(await store.ImportInitialAsync(cnc, retry, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(cnc with { StreamKey = "other" }, retry, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(supervisor with { MachineId = machine }, retry, ct));
        Assert.Null(await store.ReadAsync(supervisorMachine, ct));
        await using var siteState = new SqlCommand("UPDATE dbo.OrganizationSite SET IsActive=@active WHERE SiteId=@site;", connection);
        siteState.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = site;
        var active = siteState.Parameters.Add("@active", SqlDbType.Bit);
        active.Value = false;
        await siteState.ExecuteNonQueryAsync(ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(supervisor, actor, ct));
        Assert.Null(await store.ReadAsync(supervisorMachine, ct));
        active.Value = true;
        await siteState.ExecuteNonQueryAsync(ct);
        Assert.True(await store.ImportInitialAsync(supervisor, actor, ct));
        Assert.Equal(supervisor, await store.ReadAsync(supervisorMachine, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadRuntimeAsync(supervisorMachine, ct));
        Assert.Equal(cnc, await store.ReadRuntimeAsync(machine, ct));
        Assert.Equal(cnc, await store.ReadAsync(machine, ct));
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.Equal(actor, reader.GetGuid(0));
            Assert.Equal(originalTime, reader.GetDateTime(1));
        }
        await using var corrupt = new SqlCommand("UPDATE dbo.OrganizationMachine SET QuantityCommissionedAtUtc=NULL WHERE MachineId=@machine;", connection);
        corrupt.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        await corrupt.ExecuteNonQueryAsync(ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(machine, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadRuntimeAsync(machine, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(cnc, actor, ct));
        Assert.Equal(supervisor, await store.ReadAsync(supervisorMachine, ct));
    }
}
