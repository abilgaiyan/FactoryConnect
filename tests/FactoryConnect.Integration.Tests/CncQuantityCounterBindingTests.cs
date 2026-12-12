using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class CncQuantityCounterBindingTests
{
    [Theory]
    [InlineData("valid")]
    [InlineData("foreign-machine")]
    [InlineData("foreign-acquisition")]
    [InlineData("foreign-signal-master")]
    [InlineData("supervisor")]
    [InlineData("wrong-stream")]
    [InlineData("wrong-signal-stream")]
    [InlineData("wrong-address")]
    [InlineData("case-mismatch")]
    [InlineData("wrong-source")]
    [InlineData("wrong-key")]
    [InlineData("inverted")]
    [InlineData("numeric")]
    [InlineData("ambiguous-address")]
    [InlineData("duplicate-key")]
    public void BindingRequiresExactCommissionedCounter(string scenario)
    {
        var machine = Guid.NewGuid();
        var quantity = new ProductionQuantityMasterPayload(1, machine,
            ProductionQuantitySource.CncCounter, "production-quantity");
        var acquisition = new AcquisitionMasterPayload(1, machine, "http://localhost:5001", "device", 1);
        var mapping = new MachineSignalMappingDefinition
        {
            Source = "mtconnect", Address = "count", SignalKey = "part_count", Type = SignalType.Counter
        };
        var signals = new MachineSignalMasterPayload(1, machine, "mtconnect:DEVICE", [mapping], null, null);
        var binding = new CncQuantityCounterBinding(machine, "mtconnect:DEVICE", "mtconnect", "count", "part_count");
        switch (scenario)
        {
            case "foreign-machine": quantity = quantity with { MachineId = Guid.NewGuid() }; break;
            case "foreign-acquisition": acquisition = acquisition with { MachineId = Guid.NewGuid() }; break;
            case "foreign-signal-master": signals = signals with { MachineId = Guid.NewGuid() }; break;
            case "supervisor": quantity = quantity with { Source = ProductionQuantitySource.Supervisor,
                StreamKey = ProductionQuantityMasterPayload.SupervisorStreamKey }; break;
            case "wrong-stream": binding = binding with { AcquisitionStreamKey = "mtconnect:OTHER" }; break;
            case "wrong-signal-stream": signals = signals with { StreamKey = "mtconnect:OTHER" }; break;
            case "wrong-address": binding = binding with { Address = "other" }; break;
            case "case-mismatch": binding = binding with { Address = "COUNT" }; break;
            case "wrong-source": binding = binding with { Source = "other" }; break;
            case "wrong-key": binding = binding with { SignalKey = "other" }; break;
            case "inverted": signals = signals with { Mappings = [new MachineSignalMappingDefinition
                { Source = "mtconnect", Address = "count", SignalKey = "part_count", Type = SignalType.Counter, Invert = true }] }; break;
            case "numeric": signals = signals with { Mappings = [new MachineSignalMappingDefinition
                { Source = "mtconnect", Address = "count", SignalKey = "part_count", Type = SignalType.Numeric }] }; break;
            case "ambiguous-address": signals = signals with { Mappings = [mapping, new MachineSignalMappingDefinition
                { Source = "MTCONNECT", Address = "COUNT", SignalKey = "other", Type = SignalType.Counter }] }; break;
            case "duplicate-key": signals = signals with { Mappings = [mapping, new MachineSignalMappingDefinition
                { Source = "mtconnect", Address = "other", SignalKey = "PART_COUNT", Type = SignalType.Counter }] }; break;
        }
        if (scenario == "valid")
            binding.ValidateAgainst(quantity, acquisition, signals);
        else
            Assert.Throws<ArgumentException>(() => binding.ValidateAgainst(quantity, acquisition, signals));
    }
}
