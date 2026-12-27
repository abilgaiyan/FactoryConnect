using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class AdministrationVerification
{
    internal static void MapHistoricalVerificationMonitor(this WebApplication app)
    {
        app.MapGet("/api/admin/v1/verification/attempts", ReadAttemptsAsync)
            .RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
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
