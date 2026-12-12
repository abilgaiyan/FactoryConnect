using System.Globalization;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Edge;

// Transitional opt-in. The selection date is explicit until historical roster and
// effective-date activation semantics are qualified. Never fall back to JSON on failure.
public static class EdgePlanningSnapshotLoader
{
    public static async Task<PlanningRuntimeSnapshotPayload[]?> LoadAsync(
        IConfiguration configuration, CancellationToken cancellationToken,
        IReadOnlyList<ProductionContextMasterPayload>? contextMasters = null)
    {
        if (!configuration.GetValue<bool>("Edge:SqlPlanningEnabled") ||
            configuration.GetValue<bool>("Edge:AcquisitionOnly"))
            return null;

        var connectionString = configuration["PersistenceProviders:SqlServer:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("SQL planning requires a SQL Server connection.");
        var date = DateOnly.ParseExact(
            configuration["Edge:SqlPlanningBusinessDate"] ??
                throw new InvalidOperationException("An explicit SQL planning business date is required."),
            "yyyy-MM-dd", CultureInfo.InvariantCulture);
        Guid[] sites;
        if (contextMasters is not null)
        {
            sites = contextMasters.Select(master => master.OrganizationSiteId).Distinct().ToArray();
        }
        else
        {
        var production = configuration.GetRequiredSection("ProductionProcessing");
        var machines = production.GetSection("Machines").GetChildren().ToArray();
        var scopes = machines.Length == 0 ? [production] : machines;
        sites = scopes.Select(scope => Guid.Parse(scope["OrganizationSiteId"] ??
            throw new InvalidOperationException("An explicit organization site identity is required for SQL planning.")))
            .Distinct().ToArray();
        }
        var store = new SqlServerPlanningScheduleStore(connectionString);
        var snapshots = new List<PlanningRuntimeSnapshotPayload>();
        foreach (var site in sites)
        {
            var revision = await store.ResolveRuntimeAsync(site, date, cancellationToken);
            snapshots.Add(revision?.Snapshot ??
                throw new InvalidOperationException($"No runtime planning snapshot exists for site '{site}' on the selected business date."));
        }
        return snapshots.ToArray();
    }
}
