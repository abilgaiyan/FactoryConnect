using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Edge;

public static class EdgeSignalMasterLoader
{
    public static async Task<IReadOnlyList<MachineSignalMasterPayload>?> LoadAsync(
        IConfiguration configuration, MtConnectMachineInventory? inventory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!configuration.GetValue<bool>("Edge:SqlSignalMastersEnabled") ||
            configuration.GetValue<bool>("Edge:AcquisitionOnly"))
            return null;
        if (!configuration.GetValue<bool>("Edge:SqlAcquisitionInventoryEnabled") || inventory is null)
            throw new InvalidOperationException("SQL signal masters require SQL acquisition inventory.");
        var connection = configuration["PersistenceProviders:SqlServer:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("SQL signal masters require a SQL Server connection.");
        var store = new SqlServerMachineSignalMasterStore(connection);
        var masters = new List<MachineSignalMasterPayload>();
        foreach (var stream in inventory.ActivityStreams)
        {
            var master = await store.ReadRuntimeAsync(stream.MachineId.Value, stream.StreamKey, cancellationToken);
            masters.Add(master);
        }
        return masters.AsReadOnly();
    }
}
