using System.Globalization;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Edge;

public static class EdgeAcquisitionInventoryLoader
{
    public static async Task<MtConnectMachineInventory?> LoadAsync(
        IConfiguration configuration, CancellationToken cancellationToken, string configurationPrefix = "Edge")
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!configuration.GetValue<bool>($"{configurationPrefix}:SqlAcquisitionInventoryEnabled"))
            return null;

        var connection = configuration["PersistenceProviders:SqlServer:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("SQL acquisition inventory requires a SQL Server connection.");
        if (!Guid.TryParse(configuration[$"{configurationPrefix}:OrganizationSiteId"], out var siteId) || siteId == Guid.Empty)
            throw new InvalidOperationException("SQL acquisition inventory requires an explicit organization site identity.");
        if (!TimeSpan.TryParse(configuration["MTConnect:PollingInterval"], CultureInfo.InvariantCulture, out var polling)
            || polling <= TimeSpan.Zero)
            throw new InvalidOperationException("SQL acquisition inventory requires a positive technical polling interval.");

        var masters = await new SqlServerAcquisitionMasterStore(connection)
            .ListRuntimeAsync(siteId, cancellationToken);
        return new MtConnectMachineInventory(masters.Select(master =>
            new MtConnectMachineMaster(master.MachineId, master.BaseUri, master.DeviceKey, master.FromSequence)
                .ToOptions(polling)).ToArray());
    }
}
