using System.Security.Claims;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class ProductionContextMasterEndpoints
{
    internal static void MapProductionContextMasterEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/v1/machines/{machineId:guid}/production-context-master")
            .RequireAuthorization("AdministratorWrite");
        group.MapGet("", async (Guid machineId, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var master = await new SqlServerProductionContextMasterStore(connection).ReadAsync(machineId, http.RequestAborted);
                return master is null ? Results.NotFound() : Results.Ok(master);
            }
            catch (ArgumentException) { return Results.Problem(statusCode: 503); }
            catch (InvalidOperationException) { return Results.Problem(statusCode: 503); }
            catch (System.Text.Json.JsonException) { return Results.Problem(statusCode: 503); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();
        group.MapPost("", async (Guid machineId, ProductionContextMasterPayload request, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Headers["X-FC-Request"] != "commission-production-context-master" ||
                !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) ||
                machineId != request.MachineId)
                return Results.BadRequest();
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var created = await new SqlServerProductionContextMasterStore(connection)
                    .ImportInitialAsync(request, actorId, http.RequestAborted);
                return Results.Ok(new { machineId, created });
            }
            catch (ArgumentException) { return Results.BadRequest(new { reason = "InvalidProductionContext" }); }
            catch (InvalidOperationException) { return Results.Conflict(new { reason = "CommissioningRejected" }); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();
    }
}
