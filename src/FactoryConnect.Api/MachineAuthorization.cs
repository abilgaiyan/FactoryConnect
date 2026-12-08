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

    // Aggregate queries are not yet qualified for machine-scoped access.
    // Never expose unfiltered aggregate evidence when enforcement is enabled.
    internal static ValueTask<object?> HoldUnscopedReportingAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var config = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        return config.GetValue<bool>("Administration:EnforceMachineAccess")
            ? ValueTask.FromResult<object?>(Results.Problem(statusCode: 403, title: "Scoped reporting not yet available"))
            : next(context);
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
