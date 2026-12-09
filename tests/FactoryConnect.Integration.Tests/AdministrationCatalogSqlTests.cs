using System.Security.Claims;
using System.Text.Json;
using FactoryConnect.Api;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class AdministrationCatalogSqlTests
{
    [Fact]
    public async Task CatalogFiltersPrecedePagingAndPreserveParentScope()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var parent = Guid.NewGuid();
        var other = Guid.NewGuid();
        await using (var command = new SqlCommand("""
            INSERT dbo.AdministrationRole (RoleId,RoleName,IsSystem,IsActive)
            VALUES (NEWID(),N'Catalog Alpha',0,1),(NEWID(),N'Catalog Beta',0,0),(NEWID(),N'Literal %',0,1);
            INSERT dbo.OrganizationCompany VALUES (@parent,N'A',N'Catalog parent',1),(@other,N'B',N'Other parent',1);
            INSERT dbo.OrganizationSite VALUES
                (NEWID(),@parent,N'A',N'Other',1),
                (NEWID(),@parent,N'B',N'Gear rough',1),
                (NEWID(),@parent,N'C',N'Gear finish',0),
                (NEWID(),@other,N'D',N'Gear foreign',1);
            """, connection))
        {
            command.Parameters.Add("@parent", System.Data.SqlDbType.UniqueIdentifier).Value = parent;
            command.Parameters.Add("@other", System.Data.SqlDbType.UniqueIdentifier).Value = other;
            await command.ExecuteNonQueryAsync();
        }
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PersistenceProviders:SqlServer:ConnectionString"] = database.ConnectionString
        });
        builder.Services.AddLocalAuthentication();
        await using var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(ClaimTypes.Role, "Administrator"),
                new Claim("fc.permission", "AdministratorWrite")
            }, "Test"));
            await next(context);
        });
        app.UseAuthorization();
        app.MapAdministrationRoles();
        await app.StartAsync();
        using var client = app.GetTestClient();
        async Task CheckAsync(string path, string property, string? expected, bool hasMore)
        {
            using var response = await client.GetAsync(path);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = document.RootElement;
            Assert.Equal(hasMore, root.GetProperty("hasMore").GetBoolean());
            var items = root.GetProperty("items").EnumerateArray().ToArray();
            if (expected is null) Assert.Empty(items);
            else Assert.Equal(expected, Assert.Single(items).GetProperty(property).GetString());
        }
        const string roles = "/api/admin/v1/roles?";
        await CheckAsync(roles + "search=CATALOG&pageSize=1", "roleName", "Catalog Alpha", true);
        await CheckAsync(roles + "search=catalog&pageSize=1&page=2", "roleName", "Catalog Beta", false);
        await CheckAsync(roles + "search=catalog&active=false", "roleName", "Catalog Beta", false);
        await CheckAsync(roles + "search=catalog&active=true", "roleName", "Catalog Alpha", false);
        await CheckAsync(roles + "search=%25", "roleName", "Literal %", false);
        var sites = $"/api/admin/v1/organization/sites?parentId={parent:D}&";
        await CheckAsync(sites + "search=GEAR&pageSize=1", "code", "B", true);
        await CheckAsync(sites + "search=gear&pageSize=1&page=2", "code", "C", false);
        await CheckAsync(sites + "search=gear&pageSize=1&page=3", "code", null, false);
        await CheckAsync(sites + "search=gear&active=false", "code", "C", false);
        await CheckAsync(sites + "search=gear&active=true", "code", "B", false);
        await CheckAsync(sites + "search=foreign", "code", null, false);
        await CheckAsync("/api/admin/v1/organization/companies?search=CATALOG", "code", "A", false);
    }
}
