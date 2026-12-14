using System.Security.Claims;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class MachineSignalMasterEndpoints
{
    internal sealed record CommissionRequest(string StreamKey, MachineSignalMappingDefinition[] Mappings,
        SignalNormalizationMaster? ExecutionNormalization, SignalNormalizationMaster? MoxaStatusNormalization);

    internal static void MapMachineSignalMasterEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/v1/machines/{machineId:guid}/signal-master")
            .RequireAuthorization("AdministratorWrite");

        group.MapGet("", async (Guid machineId, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var acquisition = await new SqlServerAcquisitionMasterStore(connection)
                    .ReadAsync(machineId, http.RequestAborted);
                if (acquisition is null) return Results.NotFound();
                var streamKey = $"mtconnect:{acquisition.DeviceKey.Trim().ToUpperInvariant()}";
                var master = await new SqlServerMachineSignalMasterStore(connection)
                    .ReadAsync(machineId, streamKey, http.RequestAborted);
                return master is null ? Results.NotFound() : Results.Ok(master);
            }
            catch (ArgumentException) { return Results.Problem(statusCode: 503); }
            catch (System.Text.Json.JsonException) { return Results.Problem(statusCode: 503); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();

        group.MapPost("", async (Guid machineId, CommissionRequest request, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Headers["X-FC-Request"] != "commission-signal-master" ||
                !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
                return Results.BadRequest();
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var master = new MachineSignalMasterPayload(1, machineId, request.StreamKey, request.Mappings,
                    request.ExecutionNormalization, request.MoxaStatusNormalization);
                var created = await new SqlServerMachineSignalMasterStore(connection)
                    .ImportInitialAsync(master, actorId, http.RequestAborted);
                return Results.Ok(new { machineId, created });
            }
            catch (ArgumentException) { return Results.BadRequest(new { reason = "InvalidSignalMaster" }); }
            catch (InvalidOperationException) { return Results.Conflict(new { reason = "CommissioningRejected" }); }
            catch (System.Text.Json.JsonException) { return Results.Problem(statusCode: 503); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();
    }
}
