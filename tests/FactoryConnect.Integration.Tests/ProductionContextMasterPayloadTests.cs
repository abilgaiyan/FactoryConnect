using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class ProductionContextMasterPayloadTests
{
    [Fact]
    public void RoundTripRetainsDomainIdentityAndEffectiveBoundaries()
    {
        var start = DateTimeOffset.Parse("2026-01-01T00:00:00+05:30", System.Globalization.CultureInfo.InvariantCulture);
        var payload = new ProductionContextMasterPayload(1, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "COMP", "SITE", "LINE", "mtconnect:CNC", start,
            [new("old", start, start.AddDays(1), "order", "operation", "part", "operator"),
             new("new", start.AddDays(1), null)]);
        var restored = ProductionContextMasterPayload.Deserialize(payload.Serialize());
        Assert.Equal(payload.Contexts, restored.Contexts);
        Assert.Equal(payload.MachineId, restored.MachineId);
        Assert.Equal(payload.ActivityStreamKey, restored.ActivityStreamKey);
        Assert.Equal("part", restored.ToAssignments()[0].PartId!.Value.Value);
        Assert.Throws<ArgumentException>(() => (payload with { Contexts = [payload.Contexts[0], payload.Contexts[1] with { EffectiveFrom = start }] }).Validate());
        Assert.Throws<ArgumentException>(() => (payload with { Contexts = [payload.Contexts[0], payload.Contexts[1] with { AssignmentId = "old" }] }).Validate());
        Assert.Throws<ArgumentException>(() => (payload with { OrganizationLineId = Guid.Empty }).Validate());
    }

    [Fact]
    public void SharedAdministrativeLineRetainsDistinctOperationalScopes()
    {
        var start = DateTimeOffset.UnixEpoch;
        var company = Guid.NewGuid();
        var site = Guid.NewGuid();
        var line = Guid.NewGuid();
        var first = new ProductionContextMasterPayload(1, Guid.NewGuid(), company, site, line,
            "legacy-company", "legacy-site", "legacy-line-a", "mtconnect:A", start,
            [new("assignment-a", start, null)]);
        var second = first with
        {
            MachineId = Guid.NewGuid(),
            LineId = "legacy-line-b",
            ActivityStreamKey = "mtconnect:B",
            Contexts = [new("assignment-b", start, null)]
        };
        var a = ProductionContextMasterPayload.Deserialize(first.Serialize());
        var b = ProductionContextMasterPayload.Deserialize(second.Serialize());
        Assert.Equal(company, a.OrganizationCompanyId);
        Assert.Equal(site, a.OrganizationSiteId);
        Assert.Equal(line, a.OrganizationLineId);
        Assert.Equal(a.OrganizationLineId, b.OrganizationLineId);
        Assert.NotEqual(a.MachineId, b.MachineId);
        Assert.Equal("legacy-company", a.CompanyId);
        Assert.Equal("legacy-site", b.SiteId);
        Assert.Equal("legacy-line-a", a.LineId);
        Assert.Equal("legacy-line-b", b.LineId);
        Assert.NotEqual(a.ToAssignments()[0].ProductionLineId, b.ToAssignments()[0].ProductionLineId);
        Assert.NotEqual(a.ToAssignments()[0].MachineId, b.ToAssignments()[0].MachineId);
    }
}
