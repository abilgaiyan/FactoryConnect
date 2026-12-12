using FactoryConnect.Persistence;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryConnect.Edge;

public static class EdgeApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddFactoryConnectEdgeApplication(
        this IServiceCollection services,
        IConfiguration configuration,
        IReadOnlyList<PlanningRuntimeSnapshotPayload>? planningSnapshots = null,
        MtConnectMachineInventory? sqlInventory = null,
        IReadOnlyList<MachineSignalMasterPayload>? signalMasters = null,
        IReadOnlyList<ProductionQuantityMasterPayload>? quantityMasters = null,
        IReadOnlyList<CncQuantityCounterBinding>? cncBindings = null,
        IReadOnlyList<ProductionContextMasterPayload>? contextMasters = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration.GetValue<bool>("Edge:SqlAcquisitionInventoryEnabled") && sqlInventory is null)
            throw new InvalidOperationException("SQL acquisition inventory was selected but not loaded.");
        var inventory = sqlInventory ?? MtConnectMachineInventory.FromConfiguration(configuration);

        services.AddFactoryConnectEdgePersistence(
            configuration,
            PersistenceProviderCapabilities.All |
                PersistenceProviderCapabilities.CurrentStateAuthorityReading);
        // Explicit incident-recovery mode: retain the same persistence startup gate
        // and acquisition identities, but do not start any downstream processors.
        var acquisitionOnly = configuration.GetValue<bool>("Edge:AcquisitionOnly");
        if (acquisitionOnly)
        {
            if (string.Equals(configuration["MTConnect:AcquisitionEnabled"], "false", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Edge:AcquisitionOnly requires MTConnect acquisition to be enabled.");
            }

            return services.AddFactoryConnectMtConnectAcquisition(configuration, inventory);
        }

        if (configuration.GetValue<bool>("Edge:SqlSignalMastersEnabled") && signalMasters is null)
            throw new InvalidOperationException("SQL signal masters were selected but not loaded.");
        services.AddFactoryConnectObservationProcessing(
            configuration,
            inventory.ActivityStreams,
            signalMasters);
        services.AddFactoryConnectCurrentMachineState(
            configuration,
            inventory);
        if (configuration.GetValue<bool>("Edge:SqlQuantityMastersEnabled") && quantityMasters is null)
            throw new InvalidOperationException("SQL quantity masters were selected but not loaded.");
        if (configuration.GetValue<bool>("Edge:SqlProductionContextsEnabled") && contextMasters is null)
            throw new InvalidOperationException("SQL production contexts were selected but not loaded.");
        services.AddFactoryConnectProductionMetricInputs(
            configuration,
            inventory.ActivityStreams,
            planningSnapshots, quantityMasters, cncBindings, contextMasters);
        services.AddFactoryConnectMetricAggregation(
            configuration,
            inventory.MachineIds);
        services.AddFactoryConnectOperationalMetrics(
            configuration,
            inventory.MachineIds);
        // Restored development databases can process retained evidence without
        // contacting commissioned CNC endpoints. Production keeps its existing default.
        if (!string.Equals(configuration["MTConnect:AcquisitionEnabled"], "false", StringComparison.OrdinalIgnoreCase))
        {
            services.AddFactoryConnectMtConnectAcquisition(
                configuration,
                inventory);
        }

        return services;
    }
}
