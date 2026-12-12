using System.Globalization;
using System.Security.Claims;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class AcquisitionMasterEndpoints
{
    internal sealed record CommissionRequest(string BaseUri, string DeviceKey, string FromSequence);

    internal static void MapAcquisitionMasterEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/v1/machines/{machineId:guid}/acquisition-master")
            .RequireAuthorization("AdministratorWrite");

        group.MapGet("", async (Guid machineId, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var master = await new SqlServerAcquisitionMasterStore(connection)
                    .ReadAsync(machineId, http.RequestAborted);
                if (master is null) return Results.NotFound();
                return Results.Ok(new { master.MachineId, master.BaseUri, master.DeviceKey,
                    FromSequence = master.FromSequence.ToString(CultureInfo.InvariantCulture) });
            }
            catch (ArgumentException) { return Results.Problem(statusCode: 503); }
            catch (System.Text.Json.JsonException) { return Results.Problem(statusCode: 503); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();

        group.MapPost("", async (Guid machineId, CommissionRequest request, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Headers["X-FC-Request"] != "commission-acquisition-master" ||
                !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) ||
                !ulong.TryParse(request.FromSequence, NumberStyles.None, CultureInfo.InvariantCulture, out var sequence))
                return Results.BadRequest();
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var created = await new SqlServerAcquisitionMasterStore(connection)
                    .ImportInitialAsync(new AcquisitionMasterPayload(1, machineId, request.BaseUri, request.DeviceKey, sequence),
                        actorId, http.RequestAborted);
                return Results.Ok(new { machineId, created });
            }
            catch (ArgumentException) { return Results.BadRequest(new { reason = "InvalidAcquisitionMaster" }); }
            catch (InvalidOperationException) { return Results.Conflict(new { reason = "CommissioningRejected" }); }
            catch (System.Text.Json.JsonException) { return Results.Problem(statusCode: 503); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();
    }
}
