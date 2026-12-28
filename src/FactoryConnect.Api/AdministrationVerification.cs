using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class AdministrationVerification
{
    internal static void MapHistoricalVerificationMonitor(this WebApplication app)
    {
        const string item = "/api/admin/v1/verification/requests/{requestId:guid}";
        app.MapGet(item, (Guid requestId, HttpContext http, IConfiguration config) =>
            ProgressAsync(requestId, http, config, cancel: false))
            .RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPost(item + "/cancel", (Guid requestId, HttpContext http, IConfiguration config) =>
            ProgressAsync(requestId, http, config, cancel: true))
            .RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPost("/api/admin/v1/verification/requests", SubmitAsync)
            .RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/verification/attempts", ReadAttemptsAsync)
            .RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
    }

    private static async Task<IResult> ProgressAsync(Guid requestId, HttpContext http,
        IConfiguration config, bool cancel)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (requestId == Guid.Empty || http.Request.QueryString.HasValue)
            return Results.BadRequest();
        if (cancel && http.Request.Headers["X-FC-Request"] != "cancel-verification")
            return Results.BadRequest();
        if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) || actor == Guid.Empty ||
            !Guid.TryParse(http.User.FindFirstValue("fc.session-version"), out var version) || version == Guid.Empty)
            return Results.Forbid();
        if (cancel && await http.Request.Body.ReadAsync(new byte[1].AsMemory(), http.RequestAborted) != 0)
            return Results.BadRequest();

        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            var progress = await new SqlServerHistoricalVerificationRequestStore(connection)
                .ReadOrCancelExactAsync(requestId, cancel ? actor : null,
                    machine => MachineAuthorization.CanAccessAsync(machine, config, http), http.RequestAborted);
            if (progress is not { } current) return Results.NotFound();
            return Results.Ok(new
            {
                requestId,
                executionState = current.State,
                current.EventNumber,
                current.AttemptRecorded,
                current.AttemptOutcome
            });
        }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            http.RequestAborted.ThrowIfCancellationRequested();
            return Results.Problem(statusCode: 503);
        }
    }

    private sealed record Submission(Guid RequestId, Guid MachineId, string ResultId,
        string HistoricalVerificationContract, string Mode);

    private static readonly JsonSerializerOptions SubmissionJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    private static async Task<IResult> SubmitAsync(HttpContext http, IConfiguration config)
    {
        http.Response.Headers.CacheControl = "no-store";
        var request = http.Request;
        if (request.QueryString.HasValue || request.Headers["X-FC-Request"] != "request-verification")
            return Results.BadRequest();
        if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) || actor == Guid.Empty ||
            !Guid.TryParse(http.User.FindFirstValue("fc.session-version"), out var version) || version == Guid.Empty)
            return Results.Forbid();
        if (!request.HasJsonContentType()) return Results.StatusCode(415);

        // Enforce the same small bound for chunked and fixed-length requests.
        const int limit = 4096;
        if (request.ContentLength > limit) return Results.StatusCode(413);
        var bytes = new byte[limit + 1];
        var count = 0;
        while (count < bytes.Length)
        {
            var read = await request.Body.ReadAsync(bytes.AsMemory(count), http.RequestAborted);
            if (read == 0) break;
            count += read;
        }
        if (count > limit) return Results.StatusCode(413);
        Submission? body;
        try { body = JsonSerializer.Deserialize<Submission>(bytes.AsSpan(0, count), SubmissionJson); }
        catch (JsonException) { return Results.BadRequest(); }
        if (body is null || body.RequestId == Guid.Empty || body.MachineId == Guid.Empty ||
            body.ResultId is not { Length: 64 } || !body.ResultId.All(char.IsAsciiHexDigit) ||
            body.HistoricalVerificationContract != HistoricalVerificationBatch.VerificationContract ||
            body.Mode is not ("PendingOnly" or "Reverify"))
            return Results.BadRequest();

        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            if (!await MachineAuthorization.CanAccessAsync(body.MachineId, config, http))
                return Results.Forbid();
            var mode = body.Mode == "PendingOnly" ? HistoricalVerificationRequestMode.PendingOnly
                : HistoricalVerificationRequestMode.Reverify;
            var created = await new SqlServerHistoricalVerificationRequestStore(connection)
                .SubmitArchivedResultAsync(body.RequestId, actor, body.MachineId, body.ResultId,
                    body.HistoricalVerificationContract, mode, http.RequestAborted);
            return Results.Json(new { body.RequestId, created }, statusCode: created ? 202 : 200);
        }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (InvalidOperationException error) when (SqlServerHistoricalVerificationRequestStore.IsConflict(error))
        {
            return Results.Conflict();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            http.RequestAborted.ThrowIfCancellationRequested();
            return Results.Problem(statusCode: 503);
        }
    }

    private static async Task<IResult> ReadAttemptsAsync(HttpContext http, IConfiguration config)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.Request.QueryString.HasValue)
            return Results.BadRequest();

        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection))
            return Results.Problem(statusCode: 503);

        // All contracts and retries. Never infer a result status or backlog from these counts.
        var toExclusiveUtc = DateTimeOffset.UtcNow;
        var fromInclusiveUtc = toExclusiveUtc.AddHours(-24);
        try
        {
            var rows = await new SqlServerHistoricalVerificationMonitor(connection)
                .ReadAsync(fromInclusiveUtc, toExclusiveUtc, http.RequestAborted);
            return Results.Ok(new
            {
                fromInclusiveUtc,
                toExclusiveUtc,
                outcomes = rows.Select(row => new
                {
                    outcome = row.Outcome.ToString(),
                    row.AttemptCount,
                    row.LatestCompletionUtc
                })
            });
        }
        catch (Exception error) when (error is SqlException or InvalidOperationException or ArgumentException)
        {
            http.RequestAborted.ThrowIfCancellationRequested();
            return Results.Problem(statusCode: 503);
        }
    }
}
