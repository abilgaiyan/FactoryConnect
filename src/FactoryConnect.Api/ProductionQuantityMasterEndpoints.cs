using System.Security.Claims;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class ProductionQuantityMasterEndpoints
{
    internal sealed record CommissionRequest(ProductionQuantitySource Source, string StreamKey);

    internal static void MapProductionQuantityMasterEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/v1/machines/{machineId:guid}/quantity-master")
            .RequireAuthorization("AdministratorWrite");

        group.MapGet("", async (Guid machineId, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var master = await new SqlServerProductionQuantityMasterStore(connection)
                    .ReadAsync(machineId, http.RequestAborted);
                return master is null ? Results.NotFound() : Results.Ok(master);
            }
            catch (ArgumentException) { return Results.Problem(statusCode: 503); }
            catch (InvalidOperationException) { return Results.Problem(statusCode: 503); }
            catch (System.Text.Json.JsonException) { return Results.Problem(statusCode: 503); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();

        group.MapPost("", async (Guid machineId, CommissionRequest request, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Headers["X-FC-Request"] != "commission-quantity-master" ||
                !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
                return Results.BadRequest();
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            var master = new ProductionQuantityMasterPayload(1, machineId, request.Source, request.StreamKey);
            try { master.Validate(); }
            catch (ArgumentException) { return Results.BadRequest(new { reason = "InvalidQuantityMaster" }); }
            try
            {
                var created = await new SqlServerProductionQuantityMasterStore(connection)
                    .ImportInitialAsync(master, actorId, http.RequestAborted);
                return Results.Ok(new { machineId, created });
            }
            catch (ArgumentException) { return Results.Problem(statusCode: 503); }
            catch (InvalidOperationException) { return Results.Conflict(new { reason = "CommissioningRejected" }); }
            catch (System.Text.Json.JsonException) { return Results.Problem(statusCode: 503); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();
    }
}
