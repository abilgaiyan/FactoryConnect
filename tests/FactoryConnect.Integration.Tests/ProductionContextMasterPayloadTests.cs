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
}
