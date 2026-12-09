using System.Security.Claims;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class PlanningScheduleEndpoints
{
    internal sealed record CreateScheduleRequest(DateOnly EffectiveFrom, PlanningShiftDefinition[]? Shifts);

    internal static void MapPlanningScheduleEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/v1/sites/{siteId:guid}/planning-schedules")
            .RequireAuthorization("AdministratorWrite");

        group.MapGet("", async (Guid siteId, int? offset, int? pageSize, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var revisions = await new SqlServerPlanningScheduleStore(connection)
                    .ListAsync(siteId, offset ?? 0, pageSize ?? 25, http.RequestAborted);
                return Results.Ok(revisions);
            }
            catch (ArgumentException) { return Results.BadRequest(new { reason = "InvalidPagingOrSite" }); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();

        group.MapPost("", async (Guid siteId, CreateScheduleRequest request, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Headers["X-FC-Request"] != "create-planning-schedule" ||
                request.Shifts is null ||
                !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
                return Results.BadRequest();
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var revision = await new SqlServerPlanningScheduleStore(connection)
                    .CreateAsync(siteId, request.EffectiveFrom, request.Shifts, actorId, http.RequestAborted);
                return Results.Ok(revision);
            }
            catch (ArgumentException) { return Results.BadRequest(new { reason = "InvalidSchedule" }); }
            catch (SqlException ex) when (ex.Number == 547)
            { return Results.Conflict(new { reason = "InvalidSiteOrActor" }); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();
    }
}
