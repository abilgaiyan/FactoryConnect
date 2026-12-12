using FactoryConnect.Persistence.SqlServer;
using FactoryConnect.Abstractions;

namespace FactoryConnect.Integration.Tests;

public sealed class MachineBootstrapDocumentTests
{
    [Fact]
    public void RejectsInconsistentIdentitiesAndMissingCounterBeforeImport()
    {
        var id = Guid.NewGuid();
        var entry = new MachineBootstrapEntry(
            new(1, id, "http://localhost:5001", "device", 1),
            new(1, id, "mtconnect:DEVICE", [new MachineSignalMappingDefinition
            {
                Source = "mtconnect", Address = "count", SignalKey = "part_count", Type = SignalType.Counter
            }], null, null),
            new(1, id, ProductionQuantitySource.Supervisor, ProductionQuantityMasterPayload.SupervisorStreamKey),
            null,
            new(1, id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "C", "S", "L",
                "mtconnect:DEVICE", null, [new("CTX", DateTimeOffset.UnixEpoch, null)]));
        new MachineBootstrapDocument(1, [entry]).Validate();
        Assert.Throws<ArgumentException>(() => new MachineBootstrapDocument(1, [entry, entry]).Validate());
        Assert.Throws<ArgumentException>(() => new MachineBootstrapDocument(1,
            [entry with { Context = entry.Context with { ActivityStreamKey = "foreign" } }]).Validate());
        Assert.Throws<ArgumentException>(() => new MachineBootstrapDocument(1,
            [entry with { Quantity = new(1, id, ProductionQuantitySource.CncCounter, "production-quantity") }]).Validate());
    }
}
