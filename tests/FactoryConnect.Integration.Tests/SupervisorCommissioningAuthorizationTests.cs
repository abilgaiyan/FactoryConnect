using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using FactoryConnect.Api;
using FactoryConnect.Abstractions;
using FactoryConnect.Core.Machines;
using FactoryConnect.Api.Machines;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryConnect.Integration.Tests;

public sealed class SupervisorCommissioningAuthorizationTests
{
    [Theory]
    [InlineData(null, true, true, true, false, HttpStatusCode.Unauthorized)]
    [InlineData("Manager", true, true, true, false, HttpStatusCode.Forbidden)]
    [InlineData("Supervisor", true, true, true, false, HttpStatusCode.ServiceUnavailable)]
    [InlineData("Administrator", true, true, true, false, HttpStatusCode.ServiceUnavailable)]
    [InlineData("Supervisor", false, true, true, false, HttpStatusCode.Forbidden)]
    [InlineData("Administrator", true, false, true, false, HttpStatusCode.Forbidden)]
    [InlineData("Supervisor", true, true, false, false, HttpStatusCode.Forbidden)]
    [InlineData("Administrator", true, true, true, true, HttpStatusCode.Forbidden)]
    [InlineData("Supervisor", true, true, false, false, HttpStatusCode.ServiceUnavailable, true, "192.0.2.10")]
    [InlineData("Administrator", true, true, false, false, HttpStatusCode.ServiceUnavailable, true, "192.0.2.10")]
    [InlineData("Manager", true, true, false, false, HttpStatusCode.Forbidden, true, "192.0.2.10")]
    [InlineData(null, true, true, false, false, HttpStatusCode.Unauthorized, true, "192.0.2.10")]
    [InlineData("Supervisor", true, true, false, false, HttpStatusCode.Forbidden, true, "192.0.2.11")]
    [InlineData("Supervisor", true, true, false, true, HttpStatusCode.Forbidden, true, "192.0.2.10")]
    [InlineData("Supervisor", false, true, false, false, HttpStatusCode.Forbidden, true, "192.0.2.10")]
    [InlineData("Supervisor", true, false, false, false, HttpStatusCode.Forbidden, true, "192.0.2.10")]
    [InlineData("Supervisor", true, true, false, false, HttpStatusCode.Forbidden, true, "invalid")]
    [InlineData("Supervisor", true, true, true, false, HttpStatusCode.ServiceUnavailable, false, null, true)]
    [InlineData("Manager", true, true, true, false, HttpStatusCode.Forbidden, false, null, true)]
    [InlineData(null, true, true, true, false, HttpStatusCode.Unauthorized, false, null, true)]
    [InlineData("Supervisor", false, true, true, false, HttpStatusCode.Forbidden, false, null, true)]
    [InlineData("Supervisor", true, false, true, false, HttpStatusCode.Forbidden, false, null, true)]
    [InlineData("Supervisor", true, true, false, false, HttpStatusCode.Forbidden, false, null, true)]
    [InlineData("Supervisor", true, true, true, true, HttpStatusCode.Forbidden, false, null, true)]
    public async Task EntryRequiresAuthorizedLocalCommissioning(
        string? role, bool commissioning, bool writes, bool loopback, bool forwarded,
        HttpStatusCode expected, bool lan = false, string? trustedAddress = null, bool shared = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var writeSection = shared ? "SupervisorLocal" : "SupervisorLocalEntry";
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Commissioning:Enabled"] = commissioning.ToString(),
            ["SupervisorOperationalAccess:EnableLanAccess"] = lan.ToString(),
            ["SupervisorOperationalAccess:TrustedDashboardAddress"] = trustedAddress,
            [$"{writeSection}:EnableWrites"] = writes.ToString(),
            [$"{writeSection}:WriteConnectionString"] = ""
        });
        builder.Services.AddLocalAuthentication();
        builder.Services.AddSingleton(TimeProvider.System);
        // Other mapped endpoints require these services for route discovery.
        // Entry authorization must never resolve them.
        builder.Services.AddSingleton<ICurrentStateOwnerResolver>(_ => throw new InvalidOperationException("Unexpected owner resolution"));
        builder.Services.AddSingleton<ICurrentStateAuthorityCutProvider>(_ => throw new InvalidOperationException("Unexpected authority cut resolution"));
        builder.Services.AddSingleton<IProductionContextActivityReader>(_ => throw new InvalidOperationException("Unexpected activity reader resolution"));
        await using var app = builder.Build();
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            context.Connection.RemoteIpAddress = loopback ? IPAddress.Loopback : IPAddress.Parse("192.0.2.10");
            if (role is not null)
                context.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, "fixture-user"),
                    new Claim(ClaimTypes.Role, role),
                    new Claim("fc.permission", role is "Administrator" or "Supervisor" ? "SupervisorWrite" : "OperationalRead")
                }, "Test"));
            await next(context);
        });
        app.UseAuthorization();
        app.MapSupervisorProductionEntryEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"/api/supervisor/v1/machines/{Guid.NewGuid():D}/entries")
        {
            Content = JsonContent.Create(new LocalSupervisorEntryCreateRequest(
                Guid.NewGuid(), "assignment", "shift", start, start.AddHours(8),
                "order", "part", "operation", null, 10, 1))
        };
        if (forwarded) request.Headers.Add("X-Forwarded-For", "192.0.2.10");
        using var response = await client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData(null, null, true, "shared-writer")]
    [InlineData("false", null, false, null)]
    [InlineData("true", null, true, null)]
    [InlineData("true", "", true, "")]
    [InlineData(null, "legacy-writer", false, "legacy-writer")]
    [InlineData("true", "legacy-writer", true, "legacy-writer")]
    public void FeatureOverridesOwnBothWriterSettings(string? flag, string? writer,
        bool expectedEnabled, string? expectedWriter)
    {
        var values = new Dictionary<string, string?>
        {
            ["SupervisorLocal:EnableWrites"] = "true",
            ["SupervisorLocal:WriteConnectionString"] = "shared-writer"
        };
        if (flag is not null) values["SupervisorLocalEntry:EnableWrites"] = flag;
        if (writer is not null) values["SupervisorLocalEntry:WriteConnectionString"] = writer;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        Assert.Equal(expectedEnabled, SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalEntry"));
        Assert.Equal(expectedWriter, SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalEntry"));
        Assert.True(SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalReview"));
        Assert.Equal("shared-writer", SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalReview"));
    }

    [Fact]
    public void NoWriterProfileDoesNotEnableWritesOrBorrowReportingCredentials()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Commissioning:ReadOnlyConnectionString"] = "reader" }).Build();
        Assert.False(SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalEntry"));
        Assert.Null(SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalEntry"));
    }
}
