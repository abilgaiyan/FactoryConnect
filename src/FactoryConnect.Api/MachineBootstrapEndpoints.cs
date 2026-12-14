using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class MachineBootstrapEndpoints
{
    internal sealed record BootstrapRequest(string Document, string? ExpectedSha256);

    internal static void MapMachineBootstrapEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/v1/bootstrap/machines")
            .RequireAuthorization("AdministratorWrite");

        group.MapPost("/preview", (BootstrapRequest request, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Headers["X-FC-Request"] != "preview-machine-bootstrap")
                return Results.BadRequest();
            try
            {
                var (document, digest) = Parse(request.Document);
                return Results.Ok(new { sourceSha256 = digest, machineCount = document.Machines.Length,
                    machineIds = document.Machines.Select(entry => entry.Acquisition.MachineId).ToArray() });
            }
            catch (ArgumentException) { return Results.BadRequest(new { reason = "InvalidBootstrapDocument" }); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(new { reason = "InvalidBootstrapJson" }); }
        }).ExcludeFromDescription();

        group.MapPost("/import", async (BootstrapRequest request, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Headers["X-FC-Request"] != "import-machine-bootstrap" ||
                !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor))
                return Results.BadRequest();
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            var receipts = new List<MachineBootstrapReceipt>();
            try
            {
                var (document, digest) = Parse(request.Document);
                if (!string.Equals(digest, request.ExpectedSha256, StringComparison.Ordinal))
                    return Results.BadRequest(new { reason = "PreviewDigestMismatch" });
                await new SqlServerMachineBootstrapStore(connection).ImportAsync(
                    document, actor, receipts.Add, http.RequestAborted);
                return Results.Ok(new { sourceSha256 = digest, completed = true, receipts });
            }
            catch (ArgumentException) { return Results.Json(new { completed = false, reason = "ValidationRejected", receipts }, statusCode: 400); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(new { reason = "InvalidBootstrapJson" }); }
            catch (InvalidOperationException) { return Results.Json(new { completed = false, reason = "CommissioningRejected", receipts }, statusCode: 409); }
            catch (SqlException) { return Results.Json(new { completed = false, reason = "SqlFailure", receipts }, statusCode: 503); }
        }).ExcludeFromDescription();
    }

    internal sealed record OrganizationRequest(OrganizationBootstrapInput Organization);
    internal sealed record PlanningRequest(Guid SiteId, DateOnly EffectiveFrom,
        PlanningShiftDefinition[] Shifts, PlanningRuntimeSnapshotPayload Snapshot);

    internal static void MapSiteBootstrapEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/v1/bootstrap").RequireAuthorization("AdministratorWrite");
        group.MapPost("/organization/import", async (OrganizationRequest request, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Headers["X-FC-Request"] != "import-organization-bootstrap" ||
                !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor))
                return Results.BadRequest();
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var created = await new SqlServerOrganizationBootstrapStore(connection)
                    .ImportAsync(request.Organization, actor, http.RequestAborted);
                return Results.Ok(new { created });
            }
            catch (ArgumentException) { return Results.BadRequest(new { reason = "InvalidOrganization" }); }
            catch (InvalidOperationException) { return Results.Conflict(new { reason = "OrganizationConflict" }); }
            catch (SqlException ex) when (ex.Number is 2601 or 2627) { return Results.Conflict(new { reason = "OrganizationConflict" }); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();
        group.MapPost("/planning/import", async (PlanningRequest request, HttpContext http, IConfiguration config) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Headers["X-FC-Request"] != "import-planning-bootstrap" ||
                !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) ||
                request.Shifts is null || request.Snapshot is null)
                return Results.BadRequest();
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                var revision = await new SqlServerPlanningScheduleStore(connection).ImportInitialRuntimeAsync(
                    request.SiteId, request.EffectiveFrom, request.Shifts, actor, request.Snapshot, http.RequestAborted);
                return Results.Ok(new { revision.RevisionId, revision.RevisionNumber, revision.SiteId });
            }
            catch (ArgumentException) { return Results.BadRequest(new { reason = "InvalidPlanning" }); }
            catch (InvalidOperationException) { return Results.Conflict(new { reason = "PlanningConflict" }); }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).ExcludeFromDescription();
    }

    private static (MachineBootstrapDocument Document, string Digest) Parse(string document)
    {
        if (string.IsNullOrWhiteSpace(document) || Encoding.UTF8.GetByteCount(document) > 1024 * 1024)
            throw new ArgumentException("Bootstrap document must be between 1 byte and 1 MiB.");
        return (MachineBootstrapDocument.Read(document),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document))));
    }
}
