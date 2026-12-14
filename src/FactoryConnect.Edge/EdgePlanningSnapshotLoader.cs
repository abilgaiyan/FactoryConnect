using System.Globalization;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Edge;

// Automatic startup is limited to a single commissioned revision. Never fall back to JSON.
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
        var configuredDate = configuration["Edge:SqlPlanningBusinessDate"];
        DateOnly? date = string.IsNullOrWhiteSpace(configuredDate) ? null :
            DateOnly.ParseExact(configuredDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var now = DateTimeOffset.UtcNow;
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
            var revision = date is { } explicitDate
                ? await store.ResolveRuntimeAsync(site, explicitDate, cancellationToken)
                : await store.ResolveSingleRuntimeAsync(site, cancellationToken);
            if (date is null && revision?.Snapshot is { } snapshot &&
                ResolveBusinessDate(snapshot.Snapshot, now) < revision.EffectiveFrom)
                throw new InvalidOperationException("The commissioned planning revision is not yet effective.");
            snapshots.Add(revision?.Snapshot ??
                throw new InvalidOperationException($"No runtime planning snapshot exists for site '{site}' on the selected business date."));
        }
        return snapshots.ToArray();
    }
    // Require a common, unambiguous production-day boundary across operational lines.
    public static DateOnly ResolveBusinessDate(PlanningRuntimeSnapshot snapshot, DateTimeOffset now)
    {
        var zones = snapshot.Shifts.Select(shift => shift.TimeZoneId).Distinct(StringComparer.Ordinal).ToArray();
        if (zones.Length != 1)
            throw new InvalidOperationException("Automatic planning requires a common site time zone.");
        var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(zones[0]));
        var today = DateOnly.FromDateTime(local.DateTime);
        var time = TimeOnly.FromDateTime(local.DateTime);
        var candidates = new List<DateOnly>();
        foreach (var day in new[] { today.AddDays(-1), today })
        {
            var active = snapshot.Shifts.Where(shift => shift.EffectiveFrom <= day &&
                (shift.EffectiveTo is null || day < shift.EffectiveTo)).ToArray();
            if (active.Length == 0)
                continue;
            var boundaries = active.GroupBy(shift => shift.ProductionLineId)
                .Select(group => group.Where(shift => shift.StartDayOffset == 0)
                    .Select(shift => shift.StartsAtLocal).DefaultIfEmpty(TimeOnly.MaxValue).Min())
                .Distinct().ToArray();
            if (boundaries.Length != 1 || boundaries[0] == TimeOnly.MaxValue)
                throw new InvalidOperationException("Automatic planning requires a common production-day boundary.");
            if (day == today ? time >= boundaries[0] : time < boundaries[0])
                candidates.Add(day);
        }
        if (candidates.Count != 1)
            throw new InvalidOperationException("Production business date is ambiguous or missing; specify an explicit date.");
        return candidates[0];
    }
}
