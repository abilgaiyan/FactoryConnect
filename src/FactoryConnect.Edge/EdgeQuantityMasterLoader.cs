using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Edge;

public static class EdgeQuantityMasterLoader
{
    public static async Task<IReadOnlyList<CncQuantityCounterBinding>?> LoadCncBindingsAsync(
        IConfiguration configuration, IReadOnlyList<ProductionQuantityMasterPayload>? masters, CancellationToken cancellationToken)
    {
        if (masters is null) return null;
        var connection = configuration["PersistenceProviders:SqlServer:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("SQL CNC bindings require SQL persistence.");
        var store = new SqlServerCncCounterBindingStore(connection);
        var bindings = new List<CncQuantityCounterBinding>();
        foreach (var master in masters.Where(master => master.Source == ProductionQuantitySource.CncCounter))
            bindings.Add(await store.ReadRuntimeAsync(master.MachineId, cancellationToken));
        return bindings.AsReadOnly();
    }

    public static async Task<IReadOnlyList<ProductionQuantityMasterPayload>?> LoadAsync(
        IConfiguration configuration, MtConnectMachineInventory? inventory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!configuration.GetValue<bool>("Edge:SqlQuantityMastersEnabled") ||
            configuration.GetValue<bool>("Edge:AcquisitionOnly"))
            return null;
        if (!configuration.GetValue<bool>("Edge:SqlAcquisitionInventoryEnabled") || inventory is null)
            throw new InvalidOperationException("SQL quantity masters require SQL acquisition inventory.");
        var connection = configuration["PersistenceProviders:SqlServer:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("SQL quantity masters require a SQL Server connection.");
        var store = new SqlServerProductionQuantityMasterStore(connection);
        var masters = new List<ProductionQuantityMasterPayload>();
        foreach (var stream in inventory.ActivityStreams)
        {
            masters.Add(await store.ReadRuntimeAsync(stream.MachineId.Value, cancellationToken));
        }
        return masters.AsReadOnly();
    }
}
