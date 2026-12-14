using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Edge;

public static class EdgeProductionContextMasterLoader
{
    public static async Task<IReadOnlyList<ProductionContextMasterPayload>?> LoadAsync(
        IConfiguration configuration, MtConnectMachineInventory? inventory, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue<bool>("Edge:SqlProductionContextsEnabled") ||
            configuration.GetValue<bool>("Edge:AcquisitionOnly"))
            return null;
        if (inventory is null || !configuration.GetValue<bool>("Edge:SqlAcquisitionInventoryEnabled") ||
            !configuration.GetValue<bool>("Edge:SqlPlanningEnabled") ||
            !configuration.GetValue<bool>("Edge:SqlQuantityMastersEnabled"))
            throw new InvalidOperationException("SQL production contexts require SQL inventory, planning and quantity authority.");
        var connection = configuration["PersistenceProviders:SqlServer:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("SQL production contexts require SQL persistence.");
        var store = new SqlServerProductionContextMasterStore(connection);
        var masters = new List<ProductionContextMasterPayload>();
        foreach (var stream in inventory.ActivityStreams)
            masters.Add(await store.ReadRuntimeAsync(stream.MachineId.Value, cancellationToken));
        return masters.AsReadOnly();
    }
}
