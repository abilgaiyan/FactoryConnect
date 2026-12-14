using System.Text.Json;
using System.Text.Json.Serialization;

namespace FactoryConnect.Persistence.SqlServer;

public enum ProductionQuantitySource
{
    Unspecified = 0,
    CncCounter = 1,
    Supervisor = 2
}

public sealed record ProductionQuantityMasterPayload(
    int Version, Guid MachineId, ProductionQuantitySource Source, string StreamKey)
{
    public const string SupervisorStreamKey = "supervisor-production-quantity";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public void Validate()
    {
        if (Version != 1 || MachineId == Guid.Empty ||
            Source is not (ProductionQuantitySource.CncCounter or ProductionQuantitySource.Supervisor) ||
            string.IsNullOrWhiteSpace(StreamKey) || StreamKey != StreamKey.Trim())
            throw new ArgumentException("Invalid production quantity master.");
        if ((Source == ProductionQuantitySource.Supervisor) !=
            string.Equals(StreamKey, SupervisorStreamKey, StringComparison.Ordinal))
            throw new ArgumentException("Production quantity source and stream identity disagree.");
    }

    public string Serialize()
    {
        Validate();
        return JsonSerializer.Serialize(this, Options);
    }

    public static ProductionQuantityMasterPayload Deserialize(string json, Guid machineId)
    {
        var master = JsonSerializer.Deserialize<ProductionQuantityMasterPayload>(json, Options)
            ?? throw new ArgumentException("Production quantity master is required.");
        master.Validate();
        if (master.MachineId != machineId)
            throw new ArgumentException("Production quantity master belongs to another machine.");
        return master;
    }
}
