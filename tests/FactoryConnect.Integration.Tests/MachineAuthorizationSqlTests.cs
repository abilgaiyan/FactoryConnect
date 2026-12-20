using System.Security.Claims;
using FactoryConnect.Api;
using FactoryConnect.Api.Reporting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class MachineAuthorizationSqlTests
{
    [Fact]
    public async Task AssignmentsHierarchyAndSessionVersionControlMachineAccess()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        var ct = CancellationToken.None;
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(connection, TimeSpan.FromMinutes(2), ct);
        var users = new LocalUsers(database.ConnectionString);
        const string password = "Acceptance-test-password-1";
        await users.CreateAdminAsync("admin", password, ct);
        var admin = (await users.VerifyAsync("admin", password, ct))!.Value;
        await users.CreateAsync(admin.Id, "supervisor", password, "Supervisor", ct);
        var supervisor = (await users.VerifyAsync("supervisor", password, ct))!.Value;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PersistenceProviders:SqlServer:ConnectionString"] = database.ConnectionString,
            ["Administration:EnforceMachineAccess"] = "true"
        }).Build();
        var machine = Guid.NewGuid();
        var other = Guid.NewGuid();
        async Task ExecuteAsync(string sql)
        {
            await using var cmd = new SqlCommand(sql, connection);
            cmd.Parameters.Add("@machine", System.Data.SqlDbType.UniqueIdentifier).Value = machine;
            cmd.Parameters.Add("@other", System.Data.SqlDbType.UniqueIdentifier).Value = other;
            cmd.Parameters.Add("@admin", System.Data.SqlDbType.UniqueIdentifier).Value = admin.Id;
            cmd.Parameters.Add("@user", System.Data.SqlDbType.UniqueIdentifier).Value = supervisor.Id;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await ExecuteAsync("""
            DECLARE @c uniqueidentifier=NEWID(), @s uniqueidentifier=NEWID(),
                    @d uniqueidentifier=NEWID(), @l uniqueidentifier=NEWID();
            INSERT dbo.OrganizationCompany VALUES (@c,N'C',N'Company',1);
            INSERT dbo.OrganizationSite VALUES (@s,@c,N'S',N'Site',1);
            INSERT dbo.OrganizationDepartment VALUES (@d,@s,N'D',N'Department',1);
            INSERT dbo.OrganizationProductionLine VALUES (@l,@d,N'L',N'Line',1);
            INSERT dbo.OrganizationMachine (MachineId, ProductionLineId, Code, DisplayName, IsActive) VALUES (@machine,@l,N'M1',N'Machine 1',1),(@other,@l,N'M2',N'Machine 2',1);
            """);
        static DefaultHttpContext Context(Guid id, Guid version) => new()
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, id.ToString()),
                new Claim("fc.session-version", version.ToString())
            }, "Test"))
        };
        var adminContext = Context(admin.Id, admin.SessionVersion);
        var supervisorContext = Context(supervisor.Id, supervisor.SessionVersion);
        Assert.True(await MachineAuthorization.CanAccessAsync(machine, config, adminContext));
        Assert.False(await MachineAuthorization.CanAccessAsync(machine, config, supervisorContext));
        Assert.True(await MachineAuthorization.CanAccessAllAsync([machine, other], config, adminContext));
        Assert.False(await MachineAuthorization.CanAccessAllAsync([machine], config, supervisorContext));
        Assert.False(await MachineAuthorization.CanAccessAllAsync([], config, adminContext));
        Assert.False(await MachineAuthorization.CanAccessAllAsync([Guid.Empty], config, adminContext));
        Assert.False(await MachineAuthorization.CanAccessAllAsync([machine, Guid.NewGuid()], config, adminContext));
        Assert.False(await MachineAuthorization.CanAccessAllAsync(Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray(), config, adminContext));
        await ExecuteAsync("""
            INSERT dbo.AdministrationUserMachine(UserId,MachineId,GrantedByUserId)
            VALUES (@user,@machine,@admin);
            """);
        Assert.True(await MachineAuthorization.CanAccessAsync(machine, config, supervisorContext));
        Assert.False(await MachineAuthorization.CanAccessAsync(other, config, supervisorContext));
        Assert.True(await MachineAuthorization.CanAccessAllAsync([machine, machine], config, supervisorContext));
        Assert.False(await MachineAuthorization.CanAccessAllAsync([machine, other], config, supervisorContext));
        using var services = new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
        async Task AssertSelectedScopeAsync(DefaultHttpContext context, bool allowed, string endpointName, params Guid[] ids)
        {
            context.RequestServices = services;
            context.SetEndpoint(new Endpoint(_ => Task.CompletedTask,
                new EndpointMetadataCollection(new EndpointNameMetadata(endpointName)), endpointName));
            var request = new HistoricalFactoryOeeRequest(ids.Select(id =>
                new ProductionDayShiftReportingSourceRequest(id, "projection", "site", new DateOnly(2026, 12, 1))).ToArray());
            var invocation = new DefaultEndpointFilterInvocationContext(context, request);
            var reached = false;
            var result = await MachineAuthorization.HoldUnscopedReportingAsync(invocation, _ =>
            {
                reached = true;
                return ValueTask.FromResult<object?>(Results.Ok());
            });
            Assert.Equal(allowed, reached);
            if (!allowed)
                Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        }
        async Task AssertHistoricalProductionScopeAsync(
            DefaultHttpContext context,
            bool allowed,
            string endpointName,
            params Guid[] ids)
        {
            context.RequestServices = services;

            context.SetEndpoint(new Endpoint(
                _ => Task.CompletedTask,
                new EndpointMetadataCollection(
                    new EndpointNameMetadata(endpointName)),
                endpointName));

            var request = new HistoricalProductionHttpRequest(
                new DateOnly(2026, 10, 17),
                new DateOnly(2026, 10, 31),
                ids.Select(id =>
                    new HistoricalProductionHttpSource(
                        id, "site")).ToArray());

            var invocation =
                new DefaultEndpointFilterInvocationContext(
                    context, request);

            var reached = false;

            var result =
                await MachineAuthorization.HoldUnscopedReportingAsync(
                    invocation, _ =>
                    {
                        reached = true;
                        return ValueTask.FromResult<object?>(
                            Results.Ok());
                    });

            Assert.Equal(allowed, reached);

            if (!allowed)
                Assert.Equal(403,
                    Assert.IsAssignableFrom<IStatusCodeHttpResult>(
                        result).StatusCode);
        }

        await AssertHistoricalProductionScopeAsync(
            adminContext, true,
            "QueryHistoricalProduction", machine, other);

        await AssertHistoricalProductionScopeAsync(
            supervisorContext, true,
            "QueryHistoricalProduction", machine);

        await AssertHistoricalProductionScopeAsync(
            supervisorContext, false,
            "QueryHistoricalProduction", machine, other);

        await AssertHistoricalProductionScopeAsync(
            supervisorContext, false,
            "QueryHistoricalProduction", other);

        await AssertHistoricalProductionScopeAsync(
            adminContext, false,
            "UnrecognizedReportingEndpoint", machine);

        await AssertHistoricalProductionScopeAsync(
            adminContext, false,
            "QueryHistoricalProduction", Guid.Empty);

        await AssertHistoricalProductionScopeAsync(
            adminContext, false,
            "QueryHistoricalProduction");

        await AssertHistoricalProductionScopeAsync(
            adminContext, false,
            "QueryHistoricalProduction",
            Enumerable.Range(0, 101)
                .Select(_ => Guid.NewGuid()).ToArray());

        await AssertSelectedScopeAsync(adminContext, true, "QueryHistoricalSelectedOee", machine, other);
        await AssertSelectedScopeAsync(supervisorContext, true, "QueryHistoricalSelectedOee", machine);
        await AssertSelectedScopeAsync(supervisorContext, false, "QueryHistoricalSelectedOee", machine, other);
        await AssertSelectedScopeAsync(adminContext, false, "UnrecognizedReportingEndpoint", machine);
        await ExecuteAsync("UPDATE dbo.OrganizationCompany SET IsActive=0;");
        await AssertSelectedScopeAsync(adminContext, false, "QueryHistoricalSelectedOee", machine);
        Assert.False(await MachineAuthorization.CanAccessAllAsync([machine, other], config, adminContext));
        Assert.False(await MachineAuthorization.CanAccessAllAsync([machine], config, supervisorContext));
        Assert.False(await MachineAuthorization.CanAccessAsync(machine, config, supervisorContext));
        Assert.False(await MachineAuthorization.CanAccessAsync(machine, config, adminContext));
        await ExecuteAsync("UPDATE dbo.OrganizationCompany SET IsActive=1;");
        Assert.True(await MachineAuthorization.CanAccessAsync(machine, config, supervisorContext));
        await ExecuteAsync("DELETE dbo.AdministrationUserMachine WHERE UserId=@user AND MachineId=@machine;");
        Assert.False(await MachineAuthorization.CanAccessAsync(machine, config, supervisorContext));
        await ExecuteAsync("""
            INSERT dbo.AdministrationUserMachine(UserId,MachineId,GrantedByUserId)
            VALUES (@user,@machine,@admin);
            UPDATE dbo.LocalUser SET SessionVersion=NEWID() WHERE UserId=@user;
            """);
        Assert.False(await MachineAuthorization.CanAccessAsync(machine, config, supervisorContext));
        Assert.False(await MachineAuthorization.CanAccessAllAsync([machine], config, supervisorContext));
        var renewed = (await users.VerifyAsync("supervisor", password, ct))!.Value;
        Assert.True(await MachineAuthorization.CanAccessAsync(machine, config, Context(renewed.Id, renewed.SessionVersion)));
        Assert.True(await MachineAuthorization.CanAccessAllAsync([machine], config, Context(renewed.Id, renewed.SessionVersion)));
    }
}
