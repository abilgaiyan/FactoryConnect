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
}
