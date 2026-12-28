using System.Net.Http.Json;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FactoryConnect.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace FactoryConnect.Integration.Tests;

public sealed class AdministrationVerificationTests
{
    private const string Route = "/api/admin/v1/verification/attempts";

    internal const string Requests = "/api/admin/v1/verification/requests";

    [Theory]
    [InlineData(null, false, 401)]
    [InlineData("Supervisor", true, 403)]
    [InlineData("Manager", true, 403)]
    [InlineData("Administrator", false, 403)]
    [InlineData("Administrator", true, 403)]
    public async Task ProgressAndCancellationRequireAdministratorAndSession(string? role, bool permission, int expected)
    {
        await using var app = await StartAsync(role, permission, null);
        using var client = app.GetTestClient();
        var path = Requests + "/" + Guid.NewGuid().ToString("D");
        client.DefaultRequestHeaders.Add("X-FC-Request", "cancel-verification");
        using var read = await client.GetAsync(path);
        using var cancel = await client.PostAsync(path + "/cancel", null);
        Assert.Equal(expected, (int)read.StatusCode);
        Assert.Equal(expected, (int)cancel.StatusCode);
    }

    [Theory]
    [InlineData(null, false, 401)]
    [InlineData("Supervisor", true, 403)]
    [InlineData("Manager", true, 403)]
    [InlineData("Administrator", false, 403)]
    [InlineData("Administrator", true, 403)]
    public async Task SubmissionRequiresAdministratorPermissionAndSession(string? role, bool permission, int expected)
    {
        await using var app = await StartAsync(role, permission, null);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-FC-Request", "request-verification");
        using var response = await client.PostAsJsonAsync(Requests, new { invalid = true });
        Assert.Equal(expected, (int)response.StatusCode);
    }

    [Fact]
    public async Task SubmissionRejectsMissingIntentOverridesAndAmbiguousJsonBeforeSql()
    {
        await using var app = await StartAsync("Administrator", true, null, Guid.NewGuid(), Guid.NewGuid());
        using var client = app.GetTestClient();
        var json = JsonSerializer.Serialize(new
        {
            requestId = Guid.NewGuid(), machineId = Guid.NewGuid(), resultId = new string('A', 64),
            historicalVerificationContract = HistoricalVerificationBatch.VerificationContract, mode = "PendingOnly"
        });
        async Task<HttpStatusCode> Post(string body, string query = "")
        {
            using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(Requests + query, content);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.BadRequest, await Post(json));
        client.DefaultRequestHeaders.Add("X-FC-Request", "request-verification");
        Assert.Equal(HttpStatusCode.BadRequest, await Post(json, "?mode=Reverify"));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(json[..^1] + ",\"actorId\":null}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(json[..^1] + ",\"mode\":\"Reverify\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(json.Replace("PendingOnly", "automatic", StringComparison.Ordinal)));
        Assert.Equal((HttpStatusCode)413, await Post(new string(' ', 4097)));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Post(json));
    }

    [Theory]
    [InlineData(null, false, 401)]
    [InlineData("Supervisor", true, 403)]
    [InlineData("Manager", true, 403)]
    [InlineData("Administrator", false, 403)]
    [InlineData("Administrator", true, 503)]
    public async Task RequiresBothAdministratorAndPermission(string? role, bool permission, int expected)
    {
        await using var app = await StartAsync(role, permission, null);
        using var client = app.GetTestClient();
        using var response = await client.GetAsync(Route);
        Assert.Equal(expected, (int)response.StatusCode);
    }

    [Fact]
    public async Task RejectsWritesAndWindowOverridesAndHidesConfigurationErrors()
    {
        await using var app = await StartAsync("Administrator", true, "invalid-private-setting");
        using var client = app.GetTestClient();
        using var post = await client.PostAsync(Route, null);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
        using var query = await client.GetAsync(Route + "?hours=48");
        Assert.Equal(HttpStatusCode.BadRequest, query.StatusCode);
        using var failure = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failure.StatusCode);
        Assert.DoesNotContain("invalid-private-setting", await failure.Content.ReadAsStringAsync());
    }

    internal static async Task<WebApplication> StartAsync(string? role, bool permission, string? connection,
        Guid? actor = null, Guid? version = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["PersistenceProviders:SqlServer:ConnectionString"] = connection;
        builder.Services.AddLocalAuthentication();
        var app = builder.Build();
        app.UseAuthentication();
        // Supply the principal only. Exercise the application's real authorization policy.
        app.Use(async (context, next) =>
        {
            if (role is not null)
            {
                var identity = new ClaimsIdentity("test");
                identity.AddClaim(new Claim(ClaimTypes.Role, role));
                if (actor.HasValue) identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, actor.Value.ToString()));
                if (version.HasValue) identity.AddClaim(new Claim("fc.session-version", version.Value.ToString()));
                if (permission)
                    identity.AddClaim(new Claim("fc.permission", "AdministratorWrite"));
                context.User = new ClaimsPrincipal(identity);
            }
            await next(context);
        });
        app.UseAuthorization();
        app.MapHistoricalVerificationMonitor();
        await app.StartAsync();
        return app;
    }
}

[Trait("Category", "SqlServerIntegration")]
public sealed class AdministrationVerificationSqlTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    [Fact]
    public async Task EmptyDatabaseReturnsAnUncachedUtcDayWithoutInventingOutcomes()
    {
        await using var app = await AdministrationVerificationTests.StartAsync(
            "Administrator", true, fixture.ConnectionString);
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/api/admin/v1/verification/attempts");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        var start = root.GetProperty("fromInclusiveUtc").GetDateTimeOffset();
        var end = root.GetProperty("toExclusiveUtc").GetDateTimeOffset();
        Assert.Equal(TimeSpan.Zero, start.Offset);
        Assert.Equal(TimeSpan.Zero, end.Offset);
        Assert.Equal(TimeSpan.FromHours(24), end - start);
        Assert.Empty(root.GetProperty("outcomes").EnumerateArray());
    }
}

[Trait("Category", "SqlServerIntegration")]
public sealed class AdministrationVerificationSubmissionTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    [Fact]
    public async Task AuthorizedPostQueuesExactResultWithSessionActorAndRejectsConflictingRetries()
    {
        var seed = new SqlHistoricalVerificationLifecycleIntegrationTests(fixture);
        var (original, actor) = await seed.SubmitAsync();
        var reader = new SqlServerHistoricalVerificationRequestReader(fixture.ConnectionString);
        var target = Assert.Single((await reader.ReadBatchAsync(original, 0)).Batch.Identities);
        var machine = target.SourceCut.StreamId.MachineId.Value;
        await using var db = fixture.CreateConnection();
        await db.OpenAsync();
        await using var command = db.CreateCommand();
        command.Parameters.Add("@actor", System.Data.SqlDbType.UniqueIdentifier).Value = actor;
        command.Parameters.Add("@machine", System.Data.SqlDbType.UniqueIdentifier).Value = machine;
        command.CommandText = """
            DECLARE @c uniqueidentifier=NEWID(), @s uniqueidentifier=NEWID(),
                    @d uniqueidentifier=NEWID(), @l uniqueidentifier=NEWID();
            INSERT dbo.OrganizationCompany VALUES (@c,N'C',N'Company',1);
            INSERT dbo.OrganizationSite VALUES (@s,@c,N'S',N'Site',1);
            INSERT dbo.OrganizationDepartment VALUES (@d,@s,N'D',N'Department',1);
            INSERT dbo.OrganizationProductionLine VALUES (@l,@d,N'L',N'Line',1);
            INSERT dbo.OrganizationMachine (MachineId, ProductionLineId, Code, DisplayName, IsActive)
                VALUES (@machine,@l,N'M1',N'Machine 1',1);
            SELECT SessionVersion FROM dbo.LocalUser WHERE UserId=@actor;
            """;
        var version = (Guid)(await command.ExecuteScalarAsync())!;
        await using var app = await AdministrationVerificationTests.StartAsync(
            "Administrator", true, fixture.ConnectionString, actor, version);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-FC-Request", "request-verification");
        var id = Guid.NewGuid();
        async Task<HttpStatusCode> Post(Guid machineId, string resultId, string mode)
        {
            using var response = await client.PostAsJsonAsync(AdministrationVerificationTests.Requests,
                new { requestId = id, machineId, resultId, historicalVerificationContract = target.VerificationContract, mode });
            Assert.True(response.Headers.CacheControl?.NoStore);
            return response.StatusCode;
        }
        var key = target.Publication.ResultId!;
        Assert.Equal(HttpStatusCode.Forbidden, await Post(Guid.NewGuid(), key, "PendingOnly"));
        Assert.Equal(HttpStatusCode.NotFound, await Post(machine, new string('0', 64), "PendingOnly"));
        Assert.Equal(HttpStatusCode.Accepted, await Post(machine, key, "PendingOnly"));
        Assert.Equal(HttpStatusCode.OK, await Post(machine, key, "PendingOnly"));
        Assert.Equal(HttpStatusCode.Conflict, await Post(machine, key, "Reverify"));
        var saved = (await reader.ReadBatchAsync(id, 0)).Batch;
        Assert.Equal(actor, saved.RequestedByUserId);
        Assert.Equal(target, Assert.Single(saved.Identities));
        Assert.Equal(HistoricalVerificationRequestMode.PendingOnly, saved.Mode);
        var path = AdministrationVerificationTests.Requests + "/" + id.ToString("D");
        async Task CheckProgress(bool cancel, string state, int number, string? outcome = null)
        {
            using var response = cancel ? await client.PostAsync(path + "/cancel", null) : await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = json.RootElement;
            Assert.Equal(id, root.GetProperty("requestId").GetGuid());
            Assert.Equal(state, root.GetProperty("executionState").GetString());
            Assert.Equal(number, root.GetProperty("eventNumber").GetInt32());
            Assert.False(root.TryGetProperty("historicalVerificationStatus", out _));
            if (state is "Completed" or "Cancelled" or "Failed")
                Assert.Equal(outcome is not null, root.GetProperty("attemptRecorded").GetBoolean());
            else
                Assert.Equal(JsonValueKind.Null, root.GetProperty("attemptRecorded").ValueKind);
            Assert.Equal(outcome, root.GetProperty("attemptOutcome").GetString());
        }

        await CheckProgress(false, "Queued", 0);
        using var wrongIntent = await client.PostAsync(path + "/cancel", null);
        Assert.Equal(HttpStatusCode.BadRequest, wrongIntent.StatusCode);
        client.DefaultRequestHeaders.Remove("X-FC-Request");
        client.DefaultRequestHeaders.Add("X-FC-Request", "cancel-verification");
        using var forged = await client.PostAsJsonAsync(path + "/cancel", new { actorId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using var query = await client.PostAsync(path + "/cancel?force=true", null);
        Assert.Equal(HttpStatusCode.BadRequest, query.StatusCode);
        using var unknown = await client.GetAsync(AdministrationVerificationTests.Requests + "/" + Guid.NewGuid().ToString("D"));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        await using var stale = await AdministrationVerificationTests.StartAsync(
            "Administrator", true, fixture.ConnectionString, actor, Guid.NewGuid());
        using var denied = stale.GetTestClient();
        denied.DefaultRequestHeaders.Add("X-FC-Request", "cancel-verification");
        using var deniedRead = await denied.GetAsync(path);
        using var deniedCancel = await denied.PostAsync(path + "/cancel", null);
        Assert.Equal(HttpStatusCode.NotFound, deniedRead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deniedCancel.StatusCode);
        await CheckProgress(false, "Queued", 0);
        await CheckProgress(true, "Cancelled", 1);
        await CheckProgress(true, "Cancelled", 1);
        await CheckProgress(false, "Cancelled", 1);
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        Assert.Equal(actor, (await lifecycle.ReadAsync(id)).CancellationUserId);

        // An active claim acknowledges cancellation at a safe boundary.
        id = original;
        path = AdministrationVerificationTests.Requests + "/" + id.ToString("D");
        await using var owner = await lifecycle.TryClaimAsync(id);
        Assert.NotNull(owner);
        await CheckProgress(false, "Running", 1);
        await CheckProgress(true, "CancellationRequested", 2);
        await CheckProgress(true, "CancellationRequested", 2);
        await owner.AcknowledgeCancellationAsync();
        await CheckProgress(false, "Cancelled", 3);
        command.CommandText = "SELECT COUNT(*) FROM dbo.OperationalMetricVerificationAttempt;";
        Assert.Equal(0, (int)(await command.ExecuteScalarAsync())!);

        // Same result, distinct requests. A later attempt must not change the first receipt.
        client.DefaultRequestHeaders.Remove("X-FC-Request");
        client.DefaultRequestHeaders.Add("X-FC-Request", "request-verification");
        var runner = new SqlServerHistoricalVerificationRequestRunner(fixture.ConnectionString);
        async Task<Guid> Run(string mode, string? expected)
        {
            id = Guid.NewGuid();
            path = AdministrationVerificationTests.Requests + "/" + id.ToString("D");
            Assert.Equal(HttpStatusCode.Accepted, await Post(machine, key, mode));
            await CheckProgress(false, "Queued", 0);
            await runner.RunAsync(id);
            await CheckProgress(false, "Completed", 2, expected);
            return id;
        }
        await Run("PendingOnly", "Verified");
        var skipped = await Run("PendingOnly", null);
        await Run("Reverify", "Verified");
        id = skipped;
        path = AdministrationVerificationTests.Requests + "/" + id.ToString("D");
        await CheckProgress(false, "Completed", 2);
        Assert.Equal(2, (int)(await command.ExecuteScalarAsync())!);
    }
}
