using System.Security.Claims;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class CncCounterBindingEndpoints
{
    internal sealed record CommissionRequest(string AcquisitionStreamKey, string Source, string Address, string SignalKey);

    internal static void MapCncCounterBindingEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/v1/machines/{machineId:guid}/cnc-counter-binding")
            .RequireAuthorization("AdministratorWrite");

        group.MapGet("", async (Guid machineId, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var master = await new SqlServerCncCounterBindingStore(connection)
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
            if (http.Request.Headers["X-FC-Request"] != "commission-cnc-counter-binding" ||
                !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
                return Results.BadRequest();
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(request.AcquisitionStreamKey) ||
                string.IsNullOrWhiteSpace(request.Source) || string.IsNullOrWhiteSpace(request.Address) ||
                string.IsNullOrWhiteSpace(request.SignalKey))
                return Results.BadRequest(new { reason = "InvalidCounterBinding" });
            var master = new CncQuantityCounterBinding(machineId, request.AcquisitionStreamKey,
                request.Source, request.Address, request.SignalKey);
            try
            {
                var created = await new SqlServerCncCounterBindingStore(connection)
                    .ImportInitialAsync(master, actorId, http.RequestAborted);
                return Results.Ok(new { machineId, created });
            }
            catch (ArgumentException) { return Results.Conflict(new { reason = "CounterBindingValidationRejected" }); }
            catch (InvalidOperationException) { return Results.Conflict(new { reason = "CommissioningRejected" }); }
            catch (System.Text.Json.JsonException) { return Results.Problem(statusCode: 503); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();
    }
}
