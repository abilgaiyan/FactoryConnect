using System.Security.Claims;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class MachineAuthorization
{
    internal static RouteHandlerBuilder RequireMachineAccess(this RouteHandlerBuilder endpoint) =>
        endpoint.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var config = http.RequestServices.GetRequiredService<IConfiguration>();
            if (config.GetValue<bool>("Administration:EnforceMachineAccess"))
            {
                if (!Guid.TryParse(http.Request.RouteValues["machineId"]?.ToString(), out var machineId) ||
                    !await CanAccessAsync(machineId, config, http))
                    return Results.Problem(statusCode: 403, title: "Machine access denied");
            }
            return await next(context);
        });

    internal static async ValueTask<object?> CheckMachineRouteAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var config = http.RequestServices.GetRequiredService<IConfiguration>();
        if (config.GetValue<bool>("Administration:EnforceMachineAccess") &&
            (!Guid.TryParse(http.Request.RouteValues["machineId"]?.ToString(), out var machineId) ||
             !await CanAccessAsync(machineId, config, http)))
            return Results.Problem(statusCode: 403, title: "Machine access denied");
        return await next(context);
    }

    // Only explicitly recognized request contracts may pass the scoped reporting boundary.
    internal static async ValueTask<object?> HoldUnscopedReportingAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var config = http.RequestServices.GetRequiredService<IConfiguration>();
        if (!config.GetValue<bool>("Administration:EnforceMachineAccess")) return await next(context);
        IEnumerable<Guid>? machines = null;
        foreach (var argument in context.Arguments)
        {
            machines = argument switch
            {
                Reporting.ShiftOperationalMetricQueryRequest r => r.Sources?.Select(s => s?.MachineId ?? Guid.Empty),
                Reporting.ProductionDayOperationalMetricQueryRequest r => r.Sources?.Select(s => s?.MachineId ?? Guid.Empty),
                Reporting.ProductionDayShiftOperationalMetricQueryRequest r => r.Sources?.Select(s => s?.MachineId ?? Guid.Empty),
                Reporting.ProductionLineOeeRequest r => r.Sources?.Select(s => s?.MachineId ?? Guid.Empty),
                Reporting.FactoryOeeRequest r => r.Sources?.Select(s => s?.MachineId ?? Guid.Empty),
                Reporting.HistoricalFactoryOeeRequest r when http.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()?.EndpointName is
                    "QueryHistoricalMachineOee" or "QueryCompletionQualifiedMachineOee" or "QueryHistoricalMachineQuality" or
                    "QueryHistoricalMachineAvailabilityLoss" or "QueryHistoricalMachineDowntime" or
                    "QueryHistoricalFactoryOee" or "QueryHistoricalLineOee" or "QueryHistoricalSelectedOee" or "QueryCompletionQualifiedSelectedOee" or
                    "QueryHistoricalLineAvailabilityLoss" or "QueryHistoricalFactoryAvailabilityLoss" or
                    "QueryHistoricalLineDowntime" or "QueryHistoricalFactoryDowntime"
                    => r.Sources?.Select(s => s?.MachineId ?? Guid.Empty),
                Reporting.HistoricalProductionHttpRequest r when http.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()?.EndpointName is
                    "QueryHistoricalProduction"
                    => r.Sources?.Select(s => s?.MachineId ?? Guid.Empty),
                // Aggregates are explicitly selected-machine reports; never infer full inventory.
                _ => null
            };
            if (machines is not null) break;
        }
        var ids = machines?.Distinct().Take(101).ToArray();
        if (ids is null || ids.Length is < 1 or > 100 || ids.Contains(Guid.Empty) ||
            !await CanAccessAllAsync(ids, config, http))
            return Results.Problem(statusCode: 403, title: "Reporting scope denied");
        return await next(context);
    }

    internal static async Task<bool> CanAccessAllAsync(Guid[] ids, IConfiguration config, HttpContext http)
    {
        if (ids.Length is < 1 or > 100 || ids.Contains(Guid.Empty) ||
            http.User.Identity?.IsAuthenticated != true ||
            !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ||
            !Guid.TryParse(http.User.FindFirstValue("fc.session-version"), out var version)) return false;
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return false;
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var cmd = new SqlCommand("", db);
            var names = ids.Distinct().Select((id, index) =>
            {
                var name = "@m" + index;
                cmd.Parameters.Add(name, System.Data.SqlDbType.UniqueIdentifier).Value = id;
                return name;
            }).ToArray();
            cmd.CommandText = """
                SELECT COUNT(*) FROM dbo.OrganizationMachine m
                JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId=m.ProductionLineId
                JOIN dbo.OrganizationDepartment d ON d.DepartmentId=l.DepartmentId
                JOIN dbo.OrganizationSite s ON s.SiteId=d.SiteId
                JOIN dbo.OrganizationCompany c ON c.CompanyId=s.CompanyId
                CROSS JOIN dbo.LocalUser u
                WHERE u.UserId=@user AND u.IsActive=1 AND u.SessionVersion=@version
                  AND m.IsActive=1 AND l.IsActive=1 AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1
                  AND (u.RoleName=N'Administrator' OR EXISTS (
                      SELECT 1 FROM dbo.AdministrationUserMachine g WHERE g.UserId=u.UserId AND g.MachineId=m.MachineId))
                  AND m.MachineId IN (
                """ + string.Join(",", names) + ")";
            cmd.Parameters.Add("@user", System.Data.SqlDbType.UniqueIdentifier).Value = userId;
            cmd.Parameters.Add("@version", System.Data.SqlDbType.UniqueIdentifier).Value = version;
            return await cmd.ExecuteScalarAsync(http.RequestAborted) is int count && count == names.Length;
        }
        catch (SqlException) { return false; }
    }

    internal static async Task<IResult> ReadVisibleMachinesAsync(IConfiguration config, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!config.GetValue<bool>("Administration:EnforceMachineAccess"))
            return Results.Ok(new { enforced = false, machineIds = Array.Empty<Guid>() });
        if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ||
            !Guid.TryParse(http.User.FindFirstValue("fc.session-version"), out var version))
            return Results.Forbid();
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var cmd = new SqlCommand("""
                SELECT m.MachineId, c.CompanyId, s.SiteId, d.DepartmentId,
                       l.ProductionLineId, m.DisplayName, l.DisplayName,
                       c.DisplayName, s.DisplayName, d.DisplayName,
                       m.ProductionContextPayload, m.ProductionContextCommissionedByUserId, m.ProductionContextCommissionedAtUtc,
                       p.ProcessorKey
                FROM dbo.OrganizationMachine m
                JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId=m.ProductionLineId
                JOIN dbo.OrganizationDepartment d ON d.DepartmentId=l.DepartmentId
                JOIN dbo.OrganizationSite s ON s.SiteId=d.SiteId
                JOIN dbo.OrganizationCompany c ON c.CompanyId=s.CompanyId
                LEFT JOIN dbo.MetricInputStream stream ON stream.MachineId=m.MachineId AND stream.StreamKey=N'metric-inputs'
                LEFT JOIN dbo.MetricAggregationProcessor a ON a.MetricInputStreamRowId=stream.MetricInputStreamRowId
                    AND a.ProcessorKey=N'metric-aggregation:'+LOWER(CONVERT(nvarchar(36),m.MachineId))
                LEFT JOIN dbo.OperationalMetricProjectionProcessor p ON p.MetricAggregationProcessorRowId=a.MetricAggregationProcessorRowId
                    AND p.MetricInputStreamRowId=stream.MetricInputStreamRowId
                    AND p.ProcessorKey=N'operational-metrics:'+LOWER(CONVERT(nvarchar(36),m.MachineId))+N':builtins-v1-availability-containment-v1'
                CROSS JOIN dbo.LocalUser u
                WHERE u.UserId=@user AND u.IsActive=1 AND u.SessionVersion=@version
                  AND m.IsActive=1 AND l.IsActive=1 AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1
                  AND (u.RoleName=N'Administrator' OR EXISTS (
                      SELECT 1 FROM dbo.AdministrationUserMachine g WHERE g.UserId=u.UserId AND g.MachineId=m.MachineId))
                ORDER BY m.MachineId
                """, db);
            cmd.Parameters.Add("@user", System.Data.SqlDbType.UniqueIdentifier).Value = userId;
            cmd.Parameters.Add("@version", System.Data.SqlDbType.UniqueIdentifier).Value = version;
            var ids = new List<Guid>();
            await using var reader = await cmd.ExecuteReaderAsync(http.RequestAborted);
            var organization = new List<object>();
            var reportingSources = new List<object>();
            while (await reader.ReadAsync(http.RequestAborted))
            {
                ids.Add(reader.GetGuid(0));
                organization.Add(new
                {
                    machineId = reader.GetGuid(0), companyId = reader.GetGuid(1), siteId = reader.GetGuid(2),
                    departmentId = reader.GetGuid(3), productionLineId = reader.GetGuid(4),
                    displayName = reader.GetString(5), lineName = reader.GetString(6),
                    companyName = reader.GetString(7), siteName = reader.GetString(8), departmentName = reader.GetString(9)
                });
                if (config.GetValue<bool>("Api:SqlAcquisitionInventoryEnabled") &&
                    (!reader.IsDBNull(10) || !reader.IsDBNull(11) || !reader.IsDBNull(12)))
                {
                    if (reader.IsDBNull(10) || reader.IsDBNull(11) || reader.IsDBNull(12))
                        return Results.Problem(statusCode: 503, title: "Incomplete reporting context commissioning");
                    var payload = FactoryConnect.Persistence.SqlServer.ProductionContextMasterPayload.Deserialize(reader.GetString(10));
                    if (payload.MachineId != reader.GetGuid(0) || payload.OrganizationCompanyId != reader.GetGuid(1) ||
                        payload.OrganizationSiteId != reader.GetGuid(2) || payload.OrganizationLineId != reader.GetGuid(4))
                        return Results.Problem(statusCode: 503, title: "Reporting context ownership mismatch");
                    if (reader.IsDBNull(13)) continue;
                    reportingSources.Add(new
                    {
                        machineId = payload.MachineId,
                        processorId = reader.GetString(13),
                        siteId = payload.SiteId,
                        productionLineId = payload.LineId,
                        displayName = reader.GetString(5),
                        groupName = reader.GetString(6)
                    });
                }
            }
            return Results.Ok(new { enforced = true, machineIds = ids, organization, reportingSources });
        }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    // Callers must also enforce the permission policy for the requested operation.
    internal static async Task<bool> CanAccessAsync(Guid machineId, IConfiguration config, HttpContext http)
    {
        if (machineId == Guid.Empty || http.User.Identity?.IsAuthenticated != true ||
            !Guid.TryParse(http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId) ||
            !Guid.TryParse(http.User.FindFirstValue("fc.session-version"), out var version))
            return false;
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return false;
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var cmd = new SqlCommand("""
                SELECT CASE WHEN EXISTS (
                    SELECT 1
                    FROM dbo.LocalUser u
                    CROSS JOIN dbo.OrganizationMachine m
                    JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId=m.ProductionLineId
                    JOIN dbo.OrganizationDepartment d ON d.DepartmentId=l.DepartmentId
                    JOIN dbo.OrganizationSite s ON s.SiteId=d.SiteId
                    JOIN dbo.OrganizationCompany c ON c.CompanyId=s.CompanyId
                    WHERE u.UserId=@user AND u.IsActive=1 AND u.SessionVersion=@version
                      AND m.MachineId=@machine AND m.IsActive=1 AND l.IsActive=1
                      AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1
                      AND (u.RoleName=N'Administrator' OR EXISTS (
                          SELECT 1 FROM dbo.AdministrationUserMachine g
                          WHERE g.UserId=u.UserId AND g.MachineId=m.MachineId))
                ) THEN 1 ELSE 0 END
                """, db);
            cmd.Parameters.Add("@user", System.Data.SqlDbType.UniqueIdentifier).Value = userId;
            cmd.Parameters.Add("@version", System.Data.SqlDbType.UniqueIdentifier).Value = version;
            cmd.Parameters.Add("@machine", System.Data.SqlDbType.UniqueIdentifier).Value = machineId;
            return await cmd.ExecuteScalarAsync(http.RequestAborted) is 1;
        }
        catch (SqlException) { return false; }
    }
}
