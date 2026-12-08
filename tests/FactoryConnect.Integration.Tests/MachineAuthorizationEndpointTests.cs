using System.Net;
using System.Security.Claims;
using FactoryConnect.Api;
using FactoryConnect.Abstractions;
using FactoryConnect.Core.Machines;
using Microsoft.Extensions.DependencyInjection;
using FactoryConnect.Api.Machines;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Integration.Tests;

public sealed class MachineAuthorizationEndpointTests
{
    [Theory]
    [InlineData(false, true, true, HttpStatusCode.ServiceUnavailable)]
    [InlineData(true, true, true, HttpStatusCode.Forbidden)]
    [InlineData(true, true, false, HttpStatusCode.Forbidden)]
    [InlineData(true, false, false, HttpStatusCode.Unauthorized)]
    public async Task SupervisorMachineReadsRespectEnforcementAndAuthentication(
        bool enforce, bool authenticated, bool session, HttpStatusCode expected)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Administration:EnforceMachineAccess"] = enforce ? "true" : "false",
            ["PersistenceProviders:SqlServer:ConnectionString"] = "",
            ["Commissioning:ReadOnlyConnectionString"] = ""
        });
        builder.Services.AddLocalAuthentication();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ICurrentStateOwnerResolver>(_ => throw new InvalidOperationException("Unexpected owner resolution"));
        builder.Services.AddSingleton<ICurrentStateAuthorityCutProvider>(_ => throw new InvalidOperationException("Unexpected authority cut resolution"));
        builder.Services.AddSingleton<IProductionContextActivityReader>(_ => throw new InvalidOperationException("Unexpected activity reader resolution"));
        await using var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            if (authenticated)
            {
                var claims = new List<Claim>
                {
                    new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                    new(ClaimTypes.Role, "Administrator"),
                    new("fc.permission", "OperationalRead")
                };
                if (session) claims.Add(new Claim("fc.session-version", Guid.NewGuid().ToString()));
                context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
            }
            await next(context);
        });
        app.UseAuthorization();
        app.MapSupervisorProductionEntryEndpoints();
        app.MapSupervisorShiftIdealCycleEndpoints();
        app.MapSupervisorShiftTargetEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        var machine = Guid.NewGuid();
        var assignment = "test";
        var query = $"?assignmentId={assignment}&shiftId=shift&shiftStartsAtUtc=2026-12-08T00:00:00Z&shiftEndsAtUtc=2026-12-08T08:00:00Z";
        foreach (var route in new[] { "shift-completion", "ideal-cycle-reviews" })
        {
            using var response = await client.GetAsync($"/api/supervisor/v1/machines/{machine:D}/{route}{query}");
            if (enforce || !authenticated)
                Assert.Equal(expected, response.StatusCode);
            else
                Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.ServiceUnavailable);
        }
    }
}
