using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class CncCounterBindingStoreIntegrationTests
{
    [Fact]
    public async Task CommissioningRequiresCompleteMastersAndPreservesOriginalReceipt()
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
        var store = new SqlServerCncCounterBindingStore(database.ConnectionString);
        var binding = new CncQuantityCounterBinding(machine, "mtconnect:DEVICE", "mtconnect", "count", "part_count");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(binding, actor, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(binding, Guid.NewGuid(), ct));
        var acquisition = new AcquisitionMasterPayload(1, machine, "http://localhost:5001", "device", 1);
        var signals = new MachineSignalMasterPayload(1, machine, "mtconnect:DEVICE",
            [new MachineSignalMappingDefinition { Source = "mtconnect", Address = "count", SignalKey = "part_count", Type = SignalType.Counter },
             new MachineSignalMappingDefinition { Source = "mtconnect", Address = "other", SignalKey = "other_count", Type = SignalType.Counter }], null, null);
        var quantity = new ProductionQuantityMasterPayload(1, machine, ProductionQuantitySource.CncCounter, "production-quantity");
        await using var masters = new SqlCommand("""
            UPDATE dbo.OrganizationMachine SET AcquisitionMasterPayload=@acquisition,
                AcquisitionCommissionedByUserId=@actor, AcquisitionCommissionedAtUtc=SYSUTCDATETIME(),
                SignalMasterPayload=@signals, SignalCommissionedByUserId=@actor, SignalCommissionedAtUtc=SYSUTCDATETIME(),
                QuantityMasterPayload=@quantity, QuantityCommissionedByUserId=@actor, QuantityCommissionedAtUtc=SYSUTCDATETIME()
            WHERE MachineId=@machine;
            """, connection);
        masters.Parameters.Add("@acquisition", SqlDbType.NVarChar, -1).Value = acquisition.Serialize();
        masters.Parameters.Add("@signals", SqlDbType.NVarChar, -1).Value = signals.Serialize();
        masters.Parameters.Add("@quantity", SqlDbType.NVarChar, -1).Value = quantity.Serialize();
        masters.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
        masters.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        await masters.ExecuteNonQueryAsync(ct);
        await Assert.ThrowsAsync<ArgumentException>(() => store.ImportInitialAsync(binding with { Address = "missing" }, actor, ct));
        await using var receipt = new SqlCommand("""
            SELECT CncCounterBindingPayload, CncCounterCommissionedByUserId, CncCounterCommissionedAtUtc
            FROM dbo.OrganizationMachine WHERE MachineId=@machine;
            """, connection);
        receipt.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.True(reader.IsDBNull(0));
            Assert.True(reader.IsDBNull(1));
            Assert.True(reader.IsDBNull(2));
        }
        var results = await Task.WhenAll(store.ImportInitialAsync(binding, actor, ct), store.ImportInitialAsync(binding, actor, ct));
        Assert.Single(results, result => result);
        string originalPayload;
        DateTime originalTime;
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            originalPayload = reader.GetString(0);
            Assert.Equal(actor, reader.GetGuid(1));
            originalTime = reader.GetDateTime(2);
        }
        Assert.False(await store.ImportInitialAsync(binding, retry, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(
            binding with { Address = "other", SignalKey = "other_count" }, retry, ct));
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.Equal(originalPayload, reader.GetString(0));
            Assert.Equal(actor, reader.GetGuid(1));
            Assert.Equal(originalTime, reader.GetDateTime(2));
        }
        await using var corrupt = new SqlCommand("UPDATE dbo.OrganizationMachine SET CncCounterCommissionedAtUtc=NULL WHERE MachineId=@machine;", connection);
        corrupt.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        await corrupt.ExecuteNonQueryAsync(ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(binding, actor, ct));
    }
}
