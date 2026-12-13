using System.Text.Json;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class GajraMasterBootstrapTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private static string Read(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var path = Path.Combine(directory.FullName, "scripts", "dev", "fixtures", name);
            if (File.Exists(path))
                return File.ReadAllText(path);
            directory = directory.Parent;
        }
        throw new FileNotFoundException("Required repository bootstrap fixture not found.", name);
    }

    [Fact]
    public void CombinedBundleMatchesComponentsAndApplicationContracts()
    {
        using var bundle = JsonDocument.Parse(Read("gajra-master-bootstrap.json"));
        var root = bundle.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        var organization = root.GetProperty("organization");
        var machines = root.GetProperty("machines");
        var planning = Assert.Single(root.GetProperty("planning").EnumerateArray());
        Compare("organization", organization);
        Compare("machine", machines);
        Compare("planning", planning);

        var hierarchy = organization.Deserialize<OrganizationBootstrapInput>(Options)!;
        OrganizationBootstrapValidation.Validate(hierarchy);
        var document = MachineBootstrapDocument.Read(machines.GetRawText());
        var snapshot = PlanningRuntimeSnapshotPayload.Deserialize(planning.GetProperty("snapshot").GetRawText());
        var shifts = planning.GetProperty("shifts").Deserialize<PlanningShiftDefinition[]>(Options)!;
        PlanningScheduleValidation.Validate(shifts);

        Assert.Equal(2, document.Machines.Length);
        Assert.Equal(2, hierarchy.Machines.Length);
        Assert.Equal(9, shifts.Length);
        Assert.Equal(9, snapshot.Snapshot.Shifts.Length);
        Assert.Equal(2, snapshot.Snapshot.Planned.Length);
        Assert.Equal(3, snapshot.Snapshot.Planned.Sum(item => item.BreakWindows.Length));
        Assert.Equal(snapshot.OrganizationSiteId, planning.GetProperty("siteId").GetGuid());
        Assert.Single(hierarchy.Companies, item => item.Id == snapshot.OrganizationCompanyId);
        Assert.Single(hierarchy.Sites, item => item.Id == snapshot.OrganizationSiteId &&
            item.ParentId == snapshot.OrganizationCompanyId);
        foreach (var machine in document.Machines)
        {
            var context = machine.Context;
            var node = Assert.Single(hierarchy.Machines, item => item.Id == context.MachineId);
            Assert.Equal(context.OrganizationLineId, node.ParentId);
            Assert.Equal(snapshot.OrganizationCompanyId, context.OrganizationCompanyId);
            Assert.Equal(snapshot.OrganizationSiteId, context.OrganizationSiteId);
            Assert.Equal(snapshot.DomainCompanyId, context.CompanyId);
            Assert.Equal(snapshot.DomainSiteId, context.SiteId);
            Assert.Single(snapshot.Lines, item => item.OrganizationLineId == context.OrganizationLineId &&
                item.DomainLineId == context.LineId);
            Assert.Equal(ProductionQuantitySource.Supervisor, machine.Quantity.Source);
            Assert.Equal("supervisor-production-quantity", machine.Quantity.StreamKey);
            Assert.Null(machine.Counter);
            Assert.Contains(shifts, item => item.MachineId == context.MachineId &&
                item.ProductionLineId == context.OrganizationLineId);
        }
    }

    private static void Compare(string component, JsonElement actual)
    {
        using var expected = JsonDocument.Parse(Read($"gajra-{component}-bootstrap.json"));
        Assert.True(JsonElement.DeepEquals(expected.RootElement, actual),
            $"Combined bundle differs from {component} fixture.");
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task CombinedBundlePersistsAndExactRetryDoesNotCreateNewMasters()
    {
        using var bundle = JsonDocument.Parse(Read("gajra-master-bootstrap.json"));
        var root = bundle.RootElement;
        var hierarchy = root.GetProperty("organization").Deserialize<OrganizationBootstrapInput>(Options)!;
        var machines = MachineBootstrapDocument.Read(root.GetProperty("machines").GetRawText());
        var planning = Assert.Single(root.GetProperty("planning").EnumerateArray());
        var snapshot = PlanningRuntimeSnapshotPayload.Deserialize(planning.GetProperty("snapshot").GetRawText());
        var shifts = planning.GetProperty("shifts").Deserialize<PlanningShiftDefinition[]>(Options)!;
        var date = planning.GetProperty("effectiveFrom").Deserialize<DateOnly>(Options);
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(database.ConnectionString);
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
                VALUES (@actor, N'gajra-bootstrap-test', CONVERT(binary(32), 0x01),
                        CONVERT(binary(32), 0x02), 100000, N'Administrator', 1);
                """;
            seed.Parameters.Add("@actor", System.Data.SqlDbType.UniqueIdentifier).Value = actor;
            await seed.ExecuteNonQueryAsync();
        }
        var organizationStore = new SqlServerOrganizationBootstrapStore(database.ConnectionString);
        var machineStore = new SqlServerMachineBootstrapStore(database.ConnectionString);
        var planningStore = new SqlServerPlanningScheduleStore(database.ConnectionString);
        await organizationStore.ImportAsync(hierarchy, actor, CancellationToken.None);
        var receipts = new List<MachineBootstrapReceipt>();
        await machineStore.ImportAsync(machines, actor, receipts.Add, CancellationToken.None);
        Assert.Equal(8, receipts.Count);
        Assert.All(receipts, receipt => Assert.True(receipt.Created));
        var first = await planningStore.ImportInitialRuntimeAsync(snapshot.OrganizationSiteId,
            date, shifts, actor, snapshot, CancellationToken.None);
        await organizationStore.ImportAsync(hierarchy, actor, CancellationToken.None);
        receipts.Clear();
        await machineStore.ImportAsync(machines, actor, receipts.Add, CancellationToken.None);
        Assert.Equal(8, receipts.Count);
        Assert.All(receipts, receipt => Assert.False(receipt.Created));
        var retry = await planningStore.ImportInitialRuntimeAsync(snapshot.OrganizationSiteId,
            date, shifts, actor, snapshot, CancellationToken.None);
        Assert.Equal(first.RevisionId, retry.RevisionId);
        Assert.Equal(1L, retry.RevisionNumber);
        var resolved = await planningStore.ResolveRuntimeAsync(snapshot.OrganizationSiteId,
            date, CancellationToken.None);
        Assert.NotNull(resolved);
        Assert.NotNull(resolved.Snapshot);
        Assert.Equal(snapshot.Serialize(), resolved.Snapshot.Serialize());
        await Assert.ThrowsAsync<InvalidOperationException>(() => planningStore.ImportInitialRuntimeAsync(
            snapshot.OrganizationSiteId, date.AddDays(1), shifts, actor, snapshot, CancellationToken.None));
        Assert.Single(await planningStore.ListAsync(snapshot.OrganizationSiteId, 0, 100, CancellationToken.None));
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OrganizationMachine;";
        Assert.Equal(2L, (long)(await count.ExecuteScalarAsync() ?? 0L));
    }
}
