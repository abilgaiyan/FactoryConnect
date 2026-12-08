using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using FactoryConnect.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Integration.Tests;

public sealed class AdministrationRoleEndpointTests
{
    [Theory]
    [InlineData(null, false, HttpStatusCode.Unauthorized)]
    [InlineData("Supervisor", false, HttpStatusCode.Forbidden)]
    [InlineData("Manager", true, HttpStatusCode.Forbidden)]
    [InlineData("Administrator", false, HttpStatusCode.Forbidden)]
    [InlineData("Administrator", true, HttpStatusCode.ServiceUnavailable)]
    public async Task AdministrationRoutesRequireBothAdministratorRoleAndPermission(string? role, bool permission, HttpStatusCode expected)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PersistenceProviders:SqlServer:ConnectionString"] = ""
        });
        builder.Services.AddLocalAuthentication();
        await using var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            if (role is not null)
                context.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                    new Claim(ClaimTypes.Role, role),
                    new Claim("fc.permission", permission ? "AdministratorWrite" : "OperationalRead")
                }, "Test"));
            await next(context);
        });
        app.UseAuthorization();
        app.MapAdministrationRoles();
        await app.StartAsync();
        using var client = app.GetTestClient();
        var id = Guid.NewGuid();
        foreach (var path in new[]
        {
            "/api/admin/v1/roles", "/api/admin/v1/permissions", "/api/admin/v1/audit",
            $"/api/admin/v1/roles/{id:D}/permissions", $"/api/admin/v1/users/{id:D}/roles"
        })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(expected, response.StatusCode);
        }
        foreach (var (method, path, action, body) in new (HttpMethod, string, string, object?)[]
        {
            (HttpMethod.Post, "/api/admin/v1/roles", "write-role", new { roleName = "Custom", isActive = true }),
            (HttpMethod.Put, $"/api/admin/v1/roles/{id:D}", "write-role", new { roleName = "Custom", isActive = true }),
            (HttpMethod.Put, $"/api/admin/v1/roles/{id:D}/permissions", "write-role-permissions", new { permissionCodes = new[] { "OperationalRead" } }),
            (HttpMethod.Put, $"/api/admin/v1/users/{id:D}/roles/{id:D}", "write-user-role", null),
            (HttpMethod.Delete, $"/api/admin/v1/users/{id:D}/roles/{id:D}", "write-user-role", null)
        })
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null) request.Content = JsonContent.Create(body);
            request.Headers.Add("X-FC-Request", action);
            using var response = await client.SendAsync(request);
            Assert.Equal(expected, response.StatusCode);
            if (expected == HttpStatusCode.ServiceUnavailable)
            {
                using var missing = new HttpRequestMessage(method, path);
                if (body is not null) missing.Content = JsonContent.Create(body);
                using var rejected = await client.SendAsync(missing);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            }
        }
        if (expected == HttpStatusCode.ServiceUnavailable)
        {
            foreach (var codes in new[] { new[] { "AdministratorWrite" }, new[] { "OperationalRead", "OperationalRead" }, new[] { "Unknown" } })
            {
                using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/admin/v1/roles/{id:D}/permissions")
                { Content = JsonContent.Create(new { permissionCodes = codes }) };
                request.Headers.Add("X-FC-Request", "write-role-permissions");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
            using var invalidPage = await client.GetAsync("/api/admin/v1/audit?pageSize=101");
            Assert.Equal(HttpStatusCode.BadRequest, invalidPage.StatusCode);
        }
    }
}
