using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Edge;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class MachineSignalMasterStoreIntegrationTests
{
    [Fact]
    public async Task CommissioningRequiresAcquisitionAndPreservesOriginalReceipt()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        var ct = CancellationToken.None;
        await connection.OpenAsync(ct);
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(connection, TimeSpan.FromMinutes(2), ct);
        var machine = Guid.NewGuid();
        var site = Guid.NewGuid();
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
            VALUES (@machine,@l,N'M1',N'Machine 1',1);
            """, connection);
        seed.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = site;
        seed.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        seed.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
        seed.Parameters.Add("@retry", SqlDbType.UniqueIdentifier).Value = retry;
        await seed.ExecuteNonQueryAsync(ct);
        var acquisition = new AcquisitionMasterPayload(1, machine, "http://localhost:5001", "gg-003", 1);
        var stream = MtConnectObservationStreamId.Create(new MachineId(machine), acquisition.DeviceKey).StreamKey;
        var master = new MachineSignalMasterPayload(1, machine, stream,
            [new MachineSignalMappingDefinition
            {
                Source = "mtconnect", Address = "exec",
                SignalKey = CanonicalSignalKeys.Running, Type = SignalType.Digital
            }], new("mtconnect", "exec"), null);
        var store = new SqlServerMachineSignalMasterStore(database.ConnectionString);
        Assert.Null(await store.ReadAsync(machine, stream, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master, actor, ct));
        var acquisitionStore = new SqlServerAcquisitionMasterStore(database.ConnectionString);
        Assert.True(await acquisitionStore.ImportInitialAsync(acquisition, actor, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master, Guid.NewGuid(), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(master with { StreamKey = "wrong" }, actor, ct));
        Assert.Null(await store.ReadAsync(machine, stream, ct));
        await using var receipt = new SqlCommand("""
            SELECT SignalCommissionedByUserId, SignalCommissionedAtUtc
            FROM dbo.OrganizationMachine WHERE MachineId=@machine;
            """, connection);
        receipt.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.True(reader.IsDBNull(0));
            Assert.True(reader.IsDBNull(1));
        }
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Edge:SqlAcquisitionInventoryEnabled"] = "true",
            ["Edge:SqlSignalMastersEnabled"] = "true",
            ["Edge:OrganizationSiteId"] = site.ToString(),
            ["PersistenceProviders:SqlServer:ConnectionString"] = database.ConnectionString,
            ["MTConnect:PollingInterval"] = "00:00:01",
            ["ObservationProcessing:BatchSize"] = "100",
            ["ObservationProcessing:PollingInterval"] = "00:00:01"
        }).Build();
        var inventory = await EdgeAcquisitionInventoryLoader.LoadAsync(configuration, ct);
        Assert.NotNull(inventory);
        await Assert.ThrowsAsync<InvalidOperationException>(() => EdgeSignalMasterLoader.LoadAsync(configuration, inventory, ct));
        var results = await Task.WhenAll(store.ImportInitialAsync(master, actor, ct), store.ImportInitialAsync(master, actor, ct));
        Assert.Single(results, result => result);
        DateTime originalTime;
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.Equal(actor, reader.GetGuid(0));
            originalTime = reader.GetDateTime(1);
        }
        Assert.False(await store.ImportInitialAsync(master, retry, ct));
        var changed = master with
        {
            Mappings = [Assert.Single(master.Mappings) with { Address = "other" }],
            ExecutionNormalization = new("mtconnect", "other")
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ImportInitialAsync(changed, retry, ct));
        var restored = await store.ReadAsync(machine, stream, ct);
        Assert.NotNull(restored);
        Assert.Equal(master.Serialize(), restored.Serialize());
        Assert.Equal(acquisition, await acquisitionStore.ReadAsync(machine, ct));
        var loaded = await EdgeSignalMasterLoader.LoadAsync(configuration, inventory, ct);
        Assert.NotNull(loaded);
        Assert.Equal(master.Serialize(), Assert.Single(loaded).Serialize());
        var services = new ServiceCollection();
        services.AddFactoryConnectObservationProcessing(configuration, inventory.ActivityStreams, loaded);
        Assert.NotEmpty(services);
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection()
            .AddFactoryConnectObservationProcessing(configuration, inventory.ActivityStreams, []));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection()
            .AddFactoryConnectObservationProcessing(configuration, inventory.ActivityStreams, [master, master]));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection()
            .AddFactoryConnectObservationProcessing(configuration, inventory.ActivityStreams, [master with { StreamKey = "foreign" }]));
        await using (var corrupt = new SqlCommand("UPDATE dbo.OrganizationMachine SET SignalCommissionedAtUtc=NULL WHERE MachineId=@machine;", connection))
        {
            corrupt.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
            await corrupt.ExecuteNonQueryAsync(ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => EdgeSignalMasterLoader.LoadAsync(configuration, inventory, ct));
            corrupt.CommandText = "UPDATE dbo.OrganizationMachine SET SignalCommissionedAtUtc=@original WHERE MachineId=@machine;";
            var timestamp = corrupt.Parameters.Add("@original", SqlDbType.DateTime2);
            timestamp.Scale = 7;
            timestamp.Value = originalTime;
            await corrupt.ExecuteNonQueryAsync(ct);
        }
        await using (var reader = await receipt.ExecuteReaderAsync(ct))
        {
            Assert.True(await reader.ReadAsync(ct));
            Assert.Equal(actor, reader.GetGuid(0));
            Assert.Equal(originalTime, reader.GetDateTime(1));
        }
    }
}
