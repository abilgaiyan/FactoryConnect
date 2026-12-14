using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class MachineSignalMasterPayloadTests
{
    private static MachineSignalMasterPayload Execution() => new(
        1, Guid.NewGuid(), "mtconnect-stream",
        [new MachineSignalMappingDefinition
        {
            Source = "mtconnect", Address = "execution",
            SignalKey = CanonicalSignalKeys.Running, Type = SignalType.Digital
        }],
        new("mtconnect", "execution"), null);

    private static MachineSignalMasterPayload Moxa()
    {
        var payload = Execution();
        return payload with
        {
            Mappings = [new MachineSignalMappingDefinition
            {
                Source = "mtconnect", Address = "status",
                SignalKey = CanonicalSignalKeys.OperationalState, Type = SignalType.Enumeration
            }],
            ExecutionNormalization = null,
            MoxaStatusNormalization = new("mtconnect", "status")
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoundTripPreservesMappingAndNormalization(bool moxa)
    {
        var original = moxa ? Moxa() : Execution();
        var json = original.Serialize();
        var restored = MachineSignalMasterPayload.Deserialize(json, original.MachineId, original.StreamKey);
        Assert.Equal(json, restored.Serialize());
        Assert.Equal(original.ExecutionNormalization, restored.ExecutionNormalization);
        Assert.Equal(original.MoxaStatusNormalization, restored.MoxaStatusNormalization);
        var domain = restored.ToDomain();
        Assert.Equal(new MachineId(original.MachineId), domain.MachineId);
        Assert.Equal(Assert.Single(original.Mappings), Assert.Single(domain.Mappings));
    }

    [Fact]
    public void RejectsWrongIdentityVersionAndMissingMappings()
    {
        var payload = Execution();
        var json = payload.Serialize();
        Assert.Throws<ArgumentException>(() => MachineSignalMasterPayload.Deserialize(json, Guid.NewGuid(), payload.StreamKey));
        Assert.Throws<ArgumentException>(() => MachineSignalMasterPayload.Deserialize(json, payload.MachineId, "other"));
        Assert.Throws<ArgumentException>(() => (payload with { Version = 2 }).Validate());
        Assert.Throws<ArgumentException>(() => (payload with { MachineId = Guid.Empty }).Validate());
        Assert.Throws<ArgumentException>(() => (payload with { Mappings = [] }).Validate());
    }

    [Fact]
    public void ExecutionRejectsInversionWrongTypeAndAmbiguousAddress()
    {
        var payload = Execution();
        var mapping = Assert.Single(payload.Mappings);
        Assert.Throws<ArgumentException>(() => (payload with { Mappings = [mapping with { Invert = true }] }).Validate());
        Assert.Throws<ArgumentException>(() => (payload with { Mappings = [mapping with { Type = SignalType.Enumeration }] }).Validate());
        Assert.Throws<ArgumentException>(() => (payload with { Mappings = [mapping, mapping] }).Validate());
        Assert.Throws<ArgumentException>(() => (payload with { ExecutionNormalization = new("mtconnect", "missing") }).Validate());
    }

    [Fact]
    public void MoxaRejectsMissingNormalizationAndMixedStateSemantics()
    {
        var payload = Moxa();
        var mapping = Assert.Single(payload.Mappings);
        Assert.Throws<ArgumentException>(() => (payload with { MoxaStatusNormalization = null }).Validate());
        Assert.Throws<ArgumentException>(() => (payload with { Mappings = [mapping with { Invert = true }] }).Validate());
        Assert.Throws<ArgumentException>(() => (payload with { Mappings = [mapping, Assert.Single(Execution().Mappings)] }).Validate());
        Assert.Throws<ArgumentException>(() => (payload with { ExecutionNormalization = new("mtconnect", "status") }).Validate());
    }
}
