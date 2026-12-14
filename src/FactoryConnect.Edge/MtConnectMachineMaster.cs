using FactoryConnect.Abstractions;
using FactoryConnect.Protocols.MTConnect;

namespace FactoryConnect.Edge;

// Business identity and endpoint are independent of the technical polling policy.
// Initial sequence is a commissioning value, not the durable acquisition cursor.
public sealed record MtConnectMachineMaster(Guid MachineId, string BaseUri, string DeviceKey,
    ulong FromSequence)
{
    public MtConnectAcquisitionOptions ToOptions(TimeSpan pollingInterval)
    {
        if (MachineId == Guid.Empty || string.IsNullOrWhiteSpace(DeviceKey) ||
            !Uri.TryCreate(BaseUri, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || pollingInterval <= TimeSpan.Zero)
            throw new ArgumentException("Invalid MTConnect machine master or polling interval.");

        return new MtConnectAcquisitionOptions(new MtConnectEndpoint(endpoint),
            new MachineId(MachineId), DeviceKey, FromSequence, pollingInterval);
    }
}
