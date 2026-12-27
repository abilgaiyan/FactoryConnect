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

    internal static async Task<WebApplication> StartAsync(string? role, bool permission, string? connection)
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
