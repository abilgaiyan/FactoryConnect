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

    private static (MachineBootstrapDocument Document, string Digest) Parse(string document)
    {
        if (string.IsNullOrWhiteSpace(document) || Encoding.UTF8.GetByteCount(document) > 1024 * 1024)
            throw new ArgumentException("Bootstrap document must be between 1 byte and 1 MiB.");
        return (MachineBootstrapDocument.Read(document),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document))));
    }
}
