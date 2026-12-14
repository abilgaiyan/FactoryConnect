using System.Text.Json;
using System.Text.Json.Serialization;
using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record SignalNormalizationMaster(string Source, string Address);

public sealed record MachineSignalMasterPayload(
    int Version, Guid MachineId, string StreamKey,
    MachineSignalMappingDefinition[] Mappings,
    SignalNormalizationMaster? ExecutionNormalization,
    SignalNormalizationMaster? MoxaStatusNormalization)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public void Validate()
    {
        if (Version != 1 || MachineId == Guid.Empty || string.IsNullOrWhiteSpace(StreamKey) ||
            Mappings is null || Mappings.Length == 0)
            throw new ArgumentException("A versioned machine and stream mapping is required.");
        foreach (var mapping in Mappings)
        {
            if (mapping is null || string.IsNullOrWhiteSpace(mapping.Source) ||
                string.IsNullOrWhiteSpace(mapping.Address) || string.IsNullOrWhiteSpace(mapping.SignalKey) ||
                !Enum.IsDefined(mapping.Type))
                throw new ArgumentException("Invalid signal mapping.");
            if (IsBooleanState(mapping.SignalKey) && mapping.Type != SignalType.Digital)
                throw new ArgumentException("State-driving signals require Digital semantics.");
        }

        var operational = Mappings.Where(mapping => string.Equals(mapping.SignalKey,
            CanonicalSignalKeys.OperationalState, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (ExecutionNormalization is not null)
        {
            var mapping = Match(ExecutionNormalization);
            if (mapping.Type != SignalType.Digital || mapping.Invert ||
                !string.Equals(mapping.SignalKey, CanonicalSignalKeys.Running, StringComparison.Ordinal))
                throw new ArgumentException("Execution normalization requires a non-inverted Digital running mapping.");
        }
        if (MoxaStatusNormalization is not null)
        {
            var mapping = Match(MoxaStatusNormalization);
            if (ExecutionNormalization is not null || operational.Length != 1 || mapping != operational[0] ||
                mapping.Type != SignalType.Enumeration || mapping.Invert ||
                Mappings.Any(item => IsBooleanState(item.SignalKey)))
                throw new ArgumentException("MOXA normalization requires exclusive operational-state semantics.");
        }
        else if (operational.Length != 0)
            throw new ArgumentException("Operational state requires explicit MOXA normalization.");
    }

    private MachineSignalMappingDefinition Match(SignalNormalizationMaster normalization)
    {
        if (string.IsNullOrWhiteSpace(normalization.Source) || string.IsNullOrWhiteSpace(normalization.Address))
            throw new ArgumentException("Normalization source and address are required.");
        var matches = Mappings.Where(mapping =>
            string.Equals(mapping.Source, normalization.Source, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(mapping.Address, normalization.Address, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1)
            throw new ArgumentException("Normalization must identify exactly one mapping.");
        return matches[0];
    }

    private static bool IsBooleanState(string key) =>
        string.Equals(key, CanonicalSignalKeys.Running, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, CanonicalSignalKeys.Idle, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, CanonicalSignalKeys.Fault, StringComparison.OrdinalIgnoreCase);

    public string Serialize()
    {
        Validate();
        return JsonSerializer.Serialize(this, JsonOptions);
    }

    public static MachineSignalMasterPayload Deserialize(string json, Guid machineId, string streamKey)
    {
        var payload = JsonSerializer.Deserialize<MachineSignalMasterPayload>(json, JsonOptions)
            ?? throw new ArgumentException("Signal master payload is required.");
        payload.Validate();
        if (payload.MachineId != machineId || !string.Equals(payload.StreamKey, streamKey, StringComparison.Ordinal))
            throw new ArgumentException("Signal master identity does not match its commissioned stream.");
        return payload;
    }

    public MachineSignalMappingConfiguration ToDomain()
    {
        Validate();
        return new MachineSignalMappingConfiguration
        {
            MachineId = new MachineId(MachineId),
            Mappings = Mappings.ToArray()
        };
    }
}
