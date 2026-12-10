using System.Text.Json;
using System.Text.Json.Serialization;

namespace FactoryConnect.Persistence.SqlServer;

// FromSequence is an initial commissioning value only. This payload never owns
// or changes the durable acquisition cursor.
public sealed record AcquisitionMasterPayload(
    int Version, Guid MachineId, string BaseUri, string DeviceKey, ulong FromSequence)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public void Validate()
    {
        if (Version != 1 || MachineId == Guid.Empty ||
            string.IsNullOrWhiteSpace(DeviceKey) ||
            !string.Equals(DeviceKey, DeviceKey.Trim(), StringComparison.Ordinal) ||
            !Uri.TryCreate(BaseUri, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(endpoint.Host) || !string.IsNullOrEmpty(endpoint.UserInfo) ||
            !string.IsNullOrEmpty(endpoint.Fragment) || !string.IsNullOrEmpty(endpoint.Query))
            throw new ArgumentException("Invalid acquisition master version, machine identity, endpoint or device key.");
    }

    public string Serialize()
    {
        Validate();
        return JsonSerializer.Serialize(this, Options);
    }

    public static AcquisitionMasterPayload Deserialize(string payload, Guid expectedMachineId)
    {
        var result = JsonSerializer.Deserialize<AcquisitionMasterPayload>(payload, Options)
            ?? throw new ArgumentException("Acquisition master payload is required.", nameof(payload));
        result.Validate();
        if (result.MachineId != expectedMachineId)
            throw new ArgumentException("Acquisition master machine identity does not match its SQL owner.", nameof(payload));
        return result;
    }
}
