using FactoryConnect.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryConnect.Edge;

public static class EdgeApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddFactoryConnectEdgeApplication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var inventory = MtConnectMachineInventory.FromConfiguration(configuration);

        services.AddFactoryConnectEdgePersistence(
            configuration,
            PersistenceProviderCapabilities.All |
                PersistenceProviderCapabilities.CurrentStateAuthorityReading);
        services.AddFactoryConnectObservationProcessing(
            configuration,
            inventory.ActivityStreams);
        services.AddFactoryConnectCurrentMachineState(
            configuration,
            inventory);
        services.AddFactoryConnectProductionMetricInputs(
            configuration,
            inventory.ActivityStreams);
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
