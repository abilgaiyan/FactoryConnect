using System.Data;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class AcquisitionMasterStoreIntegrationTests
{
    [Fact]
    public async Task InitialImportIsIdempotentAndRejectsConflictingCommissioning()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        var ct = CancellationToken.None;
        await connection.OpenAsync(ct);
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(connection, TimeSpan.FromMinutes(2), ct);
        var actor = Guid.NewGuid();
        var retryActor = Guid.NewGuid();
        var inactiveActor = Guid.NewGuid();
        var site = Guid.NewGuid();
        var foreignSite = Guid.NewGuid();
        var foreignMachine = Guid.NewGuid();
        var machine = Guid.NewGuid();
        var inactive = Guid.NewGuid();
        await using var seed = new SqlCommand("""
            DECLARE @c uniqueidentifier=NEWID(), @s uniqueidentifier=@site,
                    @d uniqueidentifier=NEWID(), @l uniqueidentifier=NEWID();
            INSERT dbo.LocalUser (UserId,Username,PasswordSalt,PasswordHash,Iterations,RoleName,IsActive)
            VALUES (@actor,N'commissioner',CONVERT(binary(32),0),CONVERT(binary(32),0),100000,N'Administrator',1),
                   (@retryActor,N'retry',CONVERT(binary(32),0),CONVERT(binary(32),0),100000,N'Administrator',1),
                   (@inactiveActor,N'inactive',CONVERT(binary(32),0),CONVERT(binary(32),0),100000,N'Administrator',0);
            INSERT dbo.OrganizationCompany (CompanyId,Code,DisplayName,IsActive) VALUES (@c,N'C',N'Company',1);
            INSERT dbo.OrganizationSite (SiteId,CompanyId,Code,DisplayName,IsActive) VALUES (@s,@c,N'S',N'Site',1);
            INSERT dbo.OrganizationDepartment (DepartmentId,SiteId,Code,DisplayName,IsActive) VALUES (@d,@s,N'D',N'Department',1);
            INSERT dbo.OrganizationProductionLine (ProductionLineId,DepartmentId,Code,DisplayName,IsActive) VALUES (@l,@d,N'L',N'Line',1);
            INSERT dbo.OrganizationMachine (MachineId,ProductionLineId,Code,DisplayName,IsActive)
            VALUES (@machine,@l,N'M1',N'Machine 1',1),(@inactive,@l,N'M2',N'Machine 2',0);
            DECLARE @fd uniqueidentifier=NEWID(), @fl uniqueidentifier=NEWID();
            INSERT dbo.OrganizationSite (SiteId,CompanyId,Code,DisplayName,IsActive) VALUES (@foreignSite,@c,N'FS',N'Foreign site',1);
            INSERT dbo.OrganizationDepartment (DepartmentId,SiteId,Code,DisplayName,IsActive) VALUES (@fd,@foreignSite,N'D',N'Department',1);
            INSERT dbo.OrganizationProductionLine (ProductionLineId,DepartmentId,Code,DisplayName,IsActive) VALUES (@fl,@fd,N'L',N'Line',1);
            INSERT dbo.OrganizationMachine (MachineId,ProductionLineId,Code,DisplayName,IsActive) VALUES (@foreignMachine,@fl,N'M3',N'Machine 3',1);
            """, connection);
        seed.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = site;
        seed.Parameters.Add("@foreignSite", SqlDbType.UniqueIdentifier).Value = foreignSite;
        seed.Parameters.Add("@foreignMachine", SqlDbType.UniqueIdentifier).Value = foreignMachine;
        seed.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
        seed.Parameters.Add("@retryActor", SqlDbType.UniqueIdentifier).Value = retryActor;
        seed.Parameters.Add("@inactiveActor", SqlDbType.UniqueIdentifier).Value = inactiveActor;
        seed.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        seed.Parameters.Add("@inactive", SqlDbType.UniqueIdentifier).Value = inactive;
        await seed.ExecuteNonQueryAsync(ct);

        var store = new SqlServerAcquisitionMasterStore(database.ConnectionString);
        var master = new AcquisitionMasterPayload(1, machine, "http://localhost:5001", "GG-003", ulong.MaxValue);
        Assert.Null(await store.ReadAsync(machine, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master, Guid.NewGuid(), ct));
        Assert.Null(await store.ReadAsync(machine, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master, inactiveActor, ct));
        Assert.Null(await store.ReadAsync(machine, ct));
        await using var receipt = new SqlCommand("""
            SELECT AcquisitionCommissionedByUserId, AcquisitionCommissionedAtUtc
            FROM dbo.OrganizationMachine WHERE MachineId=@machine;
            """, connection);
        receipt.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.True(reader.IsDBNull(0));
            Assert.True(reader.IsDBNull(1));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ListRuntimeAsync(site, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ListRuntimeAsync(Guid.NewGuid(), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ListRuntimeAsync(Guid.Empty, ct));
        // Each statement is a fixed test fixture, never a caller-supplied SQL identifier.
        foreach (var (disable, enable) in new (string, string)[]
        {
            ("UPDATE dbo.OrganizationCompany SET IsActive=0;", "UPDATE dbo.OrganizationCompany SET IsActive=1;"),
            ("UPDATE dbo.OrganizationSite SET IsActive=0;", "UPDATE dbo.OrganizationSite SET IsActive=1;"),
            ("UPDATE dbo.OrganizationDepartment SET IsActive=0;", "UPDATE dbo.OrganizationDepartment SET IsActive=1;"),
            ("UPDATE dbo.OrganizationProductionLine SET IsActive=0;", "UPDATE dbo.OrganizationProductionLine SET IsActive=1;")
        })
        {
            await using var deactivate = new SqlCommand(disable, connection);
            await deactivate.ExecuteNonQueryAsync(ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master, actor, ct));
            Assert.Null(await store.ReadAsync(machine, ct));
            await using var reactivate = new SqlCommand(enable, connection);
            await reactivate.ExecuteNonQueryAsync(ct);
        }
        var results = await Task.WhenAll(store.ImportInitialAsync(master, actor, ct), store.ImportInitialAsync(master, actor, ct));
        Assert.Single(results, result => result);
        Assert.Equal(master, await store.ReadAsync(machine, ct));
        var foreignMaster = master with { MachineId = foreignMachine, DeviceKey = "foreign" };
        Assert.True(await store.ImportInitialAsync(foreignMaster, actor, ct));
        Assert.Equal(master, Assert.Single(await store.ListRuntimeAsync(site, ct)));
        Assert.Equal(foreignMaster, Assert.Single(await store.ListRuntimeAsync(foreignSite, ct)));
        await using (var toggle = new SqlCommand("UPDATE dbo.OrganizationMachine SET IsActive=1 WHERE MachineId=@id;", connection))
        {
            toggle.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = inactive;
            await toggle.ExecuteNonQueryAsync(ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.ListRuntimeAsync(site, ct));
            toggle.CommandText = "UPDATE dbo.OrganizationMachine SET IsActive=0 WHERE MachineId=@id;";
            await toggle.ExecuteNonQueryAsync(ct);
        }
        Assert.Equal(master, Assert.Single(await store.ListRuntimeAsync(site, ct)));
        DateTime originalTimestamp;
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.Equal(actor, reader.GetGuid(0));
            originalTimestamp = reader.GetDateTime(1);
        }
        Assert.False(await store.ImportInitialAsync(master, retryActor, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master, inactiveActor, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master with { DeviceKey = "other" }, actor, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master with { BaseUri = "http://localhost:5002" }, actor, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master with { FromSequence = 1 }, actor, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master with { MachineId = inactive }, actor, ct));
        var missing = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master with { MachineId = missing }, actor, ct));
        Assert.Null(await store.ReadAsync(inactive, ct));
        Assert.Null(await store.ReadAsync(missing, ct));
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.Equal(actor, reader.GetGuid(0));
            Assert.Equal(originalTimestamp, reader.GetDateTime(1));
        }
        Assert.Equal(master, await store.ReadAsync(machine, ct));
    }
}
