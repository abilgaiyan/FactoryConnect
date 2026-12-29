using FactoryConnect.Dashboard;
using Microsoft.Extensions.Options;

string[] SupervisorEntryMethods = [HttpMethods.Get, HttpMethods.Post];

const string shiftReportingPath = "api/reporting/v1/operational-metrics/shifts/query";
const string productionDayReportingPath = "api/reporting/v1/operational-metrics/production-days/query";
const string productionDayShiftReportingPath = "api/reporting/v1/operational-metrics/production-day-shifts/query";
const string currentMachineStatePrefix = "/api/machines/v1/";
const string currentMachineStateSuffix = "/current-state";

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IValidateOptions<DashboardOptions>, DashboardOptionsValidator>();
builder.Services
    .AddOptions<DashboardOptions>()
    .Bind(builder.Configuration.GetSection(DashboardOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddHttpClient(ReportingGateway.ClientName, client =>
    client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
builder.Services.AddSingleton<ReportingGateway>();

var app = builder.Build();

app.UseStaticFiles();

app.MapPost("/api/auth/v1/login", (HttpContext context, ReportingGateway gateway) =>
    gateway.ForwardAsync(context, "api/auth/v1/login", HttpMethod.Post));
app.MapGet("/api/auth/v1/users", (HttpContext context, ReportingGateway gateway) =>
    gateway.ForwardAsync(context, "api/auth/v1/users", HttpMethod.Get));
app.MapPost("/api/auth/v1/users", (HttpContext context, ReportingGateway gateway) =>
    gateway.ForwardAsync(context, "api/auth/v1/users", HttpMethod.Post));
app.MapPut("/api/auth/v1/users/{userId:guid}/access", (Guid userId, HttpContext context, ReportingGateway gateway) =>
    gateway.ForwardAsync(context, $"api/auth/v1/users/{userId:D}/access", HttpMethod.Put));
app.MapPut("/api/auth/v1/users/{userId:guid}/password", (Guid userId, HttpContext context, ReportingGateway gateway) =>
    gateway.ForwardAsync(context, $"api/auth/v1/users/{userId:D}/password", HttpMethod.Put));
string[] administrationGetPostMethods = ["GET", "POST"];
string[] administrationGetMethods = ["GET"];
string[] administrationPutMethods = ["PUT"];
string[] administrationPutGetMethods = ["PUT", "GET"];
string[] administrationPutDeleteMethods = ["PUT", "DELETE"];
// Explicit administration allowlist; upstream enforces AdministratorWrite and write intent.
app.MapMethods("/api/admin/v1/roles", administrationGetPostMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/roles" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/permissions", administrationGetMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/permissions" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapGet("/api/admin/v1/verification/requests/{requestId:guid}", (HttpContext context, ReportingGateway gateway, Guid requestId) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/verification/requests/{requestId:D}" +
        context.Request.QueryString.Value, HttpMethod.Get);
});
app.MapPost("/api/admin/v1/verification/requests/{requestId:guid}/cancel", (HttpContext context, ReportingGateway gateway, Guid requestId) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/verification/requests/{requestId:D}/cancel" +
        context.Request.QueryString.Value, HttpMethod.Post);
});
app.MapPost("/api/admin/v1/verification/requests", (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/verification/requests" + context.Request.QueryString.Value, HttpMethod.Post);
});
app.MapMethods("/api/admin/v1/verification/attempts", administrationGetMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/verification/attempts" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/roles/{roleId:guid}", administrationPutMethods, (HttpContext context, ReportingGateway gateway, Guid roleId) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/roles/{roleId:D}" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/roles/{roleId:guid}/permissions", administrationPutGetMethods, (HttpContext context, ReportingGateway gateway, Guid roleId) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/roles/{roleId:D}/permissions" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/users/{userId:guid}/roles/{roleId:guid}", administrationPutDeleteMethods, (HttpContext context, ReportingGateway gateway, Guid userId, Guid roleId) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/users/{userId:D}/roles/{roleId:D}" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/users/{userId:guid}/roles", administrationGetMethods, (HttpContext context, ReportingGateway gateway, Guid userId) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/users/{userId:D}/roles" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/audit/organization", administrationGetMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/audit/organization" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/audit/machine-access", administrationGetMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/audit/machine-access" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/audit", administrationGetMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/audit" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/organization/companies", administrationGetPostMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/organization/companies" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/organization/sites", administrationGetPostMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/organization/sites" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/organization/departments", administrationGetPostMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/organization/departments" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/organization/production-lines", administrationGetPostMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/organization/production-lines" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/organization/machines", administrationGetPostMethods, (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/admin/v1/organization/machines" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/organization/companies/{id:guid}", administrationPutMethods, (HttpContext context, ReportingGateway gateway, Guid id) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/organization/companies/{id:D}" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/organization/sites/{id:guid}", administrationPutMethods, (HttpContext context, ReportingGateway gateway, Guid id) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/organization/sites/{id:D}" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/organization/departments/{id:guid}", administrationPutMethods, (HttpContext context, ReportingGateway gateway, Guid id) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/organization/departments/{id:D}" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/organization/production-lines/{id:guid}", administrationPutMethods, (HttpContext context, ReportingGateway gateway, Guid id) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/organization/production-lines/{id:D}" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/organization/machines/{id:guid}", administrationPutMethods, (HttpContext context, ReportingGateway gateway, Guid id) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/organization/machines/{id:D}" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/users/{userId:guid}/machines/{machineId:guid}", administrationPutDeleteMethods, (HttpContext context, ReportingGateway gateway, Guid userId, Guid machineId) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/users/{userId:D}/machines/{machineId:D}" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});
app.MapMethods("/api/admin/v1/users/{userId:guid}/machines", administrationGetMethods, (HttpContext context, ReportingGateway gateway, Guid userId) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, $"api/admin/v1/users/{userId:D}/machines" + context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
});

// Planning revisions and machine masters use the same explicit administrator
// transport as organization administration. The API retains authorization and write-intent checks.
app.MapMethods("/api/admin/v1/sites/{siteId:guid}/planning-schedules", administrationGetPostMethods,
    (HttpContext context, ReportingGateway gateway, Guid siteId) =>
    {
        context.Response.Headers.CacheControl = "no-store";
        return gateway.ForwardAsync(context, $"api/admin/v1/sites/{siteId:D}/planning-schedules" +
            context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
    });

foreach (var master in new[] { "acquisition-master", "signal-master", "quantity-master", "production-context-master", "cnc-counter-binding" })
{
    app.MapMethods("/api/admin/v1/machines/{machineId:guid}/" + master, administrationGetPostMethods,
        (HttpContext context, ReportingGateway gateway, Guid machineId) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return gateway.ForwardAsync(context, $"api/admin/v1/machines/{machineId:D}/{master}" +
                context.Request.QueryString.Value, new HttpMethod(context.Request.Method));
        });
}

// Only the existing administrator bootstrap commands are forwarded.
foreach (var command in new[] { "machines/preview", "machines/import", "organization/import", "planning/import" })
{
    app.MapPost("/api/admin/v1/bootstrap/" + command, (HttpContext context, ReportingGateway gateway) =>
    {
        context.Response.Headers.CacheControl = "no-store";
        return gateway.ForwardAsync(context, "api/admin/v1/bootstrap/" + command +
            context.Request.QueryString.Value, HttpMethod.Post);
    });
}

app.MapGet("/api/auth/v1/visible-machines", (HttpContext context, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return gateway.ForwardAsync(context, "api/auth/v1/visible-machines", HttpMethod.Get);
});
app.MapGet("/api/auth/v1/me", (HttpContext context, ReportingGateway gateway) =>
    gateway.ForwardAsync(context, "api/auth/v1/me", HttpMethod.Get));
app.MapPost("/api/auth/v1/logout", (HttpContext context, ReportingGateway gateway) =>
    gateway.ForwardAsync(context, "api/auth/v1/logout", HttpMethod.Post));

app.MapGet("/api/commissioning/v1/snapshot", async (
    HttpContext context, IConfiguration configuration, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (!CommissioningDashboardAccess.Allows(context, configuration))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await gateway.ForwardAsync(context, "api/commissioning/v1/snapshot", HttpMethod.Get).ConfigureAwait(false);
});


// Exact opt-in CNC diagnostic preview route. Only local browser requests can
// reach the local API; do not expose an arbitrary supervisor proxy.
app.MapPost("/api/supervisor/cnc-shift-evidence-preview", async (
    HttpContext context, IConfiguration configuration, ReportingGateway gateway) =>
{
    if (!configuration.GetValue<bool>("CncShiftPreview:EnableGateway") ||
        context.Connection.RemoteIpAddress is not { } remote ||
        !System.Net.IPAddress.IsLoopback(remote) ||
        context.Request.Headers.ContainsKey("Forwarded") ||
        context.Request.Headers.Keys.Any(static key =>
            key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await gateway.ForwardAsync(context,
        "api/supervisor/cnc-shift-evidence-preview", HttpMethod.Post)
        .ConfigureAwait(false);
});

// Explicit supervisor entry gateway; LAN proxy transport requires opt-in.
app.MapMethods("/api/supervisor/v1/machines/{machineId:guid}/entries",
    SupervisorEntryMethods, async (HttpContext context, IConfiguration configuration,
        ReportingGateway gateway, Guid machineId) =>
{
    if (!SupervisorLocalGatewayConfiguration.IsEnabled(configuration, "SupervisorLocalEntry") ||
        !SupervisorOperationalDashboardAccess.Allows(context, configuration))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    var relativePath = $"api/supervisor/v1/machines/{machineId:D}/entries" +
        context.Request.QueryString.Value;
    await gateway.ForwardAsync(context, relativePath,
        HttpMethods.IsGet(context.Request.Method) ? HttpMethod.Get : HttpMethod.Post)
        .ConfigureAwait(false);
});

// Explicit supervisor shift-target history and revision gateway.
app.MapMethods("/api/supervisor/v1/machines/{machineId:guid}/shift-targets",
    SupervisorEntryMethods, async (HttpContext context, IConfiguration configuration,
        ReportingGateway gateway, Guid machineId) =>
{
    if (!SupervisorLocalGatewayConfiguration.IsEnabled(configuration, "SupervisorLocalShiftTarget") ||
        !SupervisorOperationalDashboardAccess.Allows(context, configuration))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    var relativePath = $"api/supervisor/v1/machines/{machineId:D}/shift-targets" +
        context.Request.QueryString.Value;
    await gateway.ForwardAsync(context, relativePath,
        HttpMethods.IsGet(context.Request.Method) ? HttpMethod.Get : HttpMethod.Post)
        .ConfigureAwait(false);
});

// Explicit operational ideal cycle gateway.
app.MapMethods("/api/supervisor/v1/machines/{machineId:guid}/ideal-cycles",
    SupervisorEntryMethods, async (HttpContext context, IConfiguration configuration,
        ReportingGateway gateway, Guid machineId) =>
{
    if (!SupervisorLocalGatewayConfiguration.IsEnabled(configuration, "SupervisorLocalShiftIdealCycle") ||
        !SupervisorOperationalDashboardAccess.Allows(context, configuration))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    var relativePath = $"api/supervisor/v1/machines/{machineId:D}/ideal-cycles" +
        context.Request.QueryString.Value;
    await gateway.ForwardAsync(context, relativePath,
        HttpMethods.IsGet(context.Request.Method) ? HttpMethod.Get : HttpMethod.Post)
        .ConfigureAwait(false);
});

// Explicit supervisor review/revision routes. Never proxy an arbitrary API path.
// The gateway opt-in and the API's commissioning/write checks are independent.
string[] supervisorReviewReadPaths =
[
    "/api/supervisor/v1/machines/{machineId:guid}/shift-completion",
    "/api/supervisor/v1/machines/{machineId:guid}/ideal-cycle-reviews",
    "/api/supervisor/v1/machines/{machineId:guid}/accepted-ideal-time",
    "/api/supervisor/v1/machines/{machineId:guid}/accepted-quality",
    "/api/supervisor/v1/machines/{machineId:guid}/approved-demo-evidence",
    "/api/supervisor/v1/machines/{machineId:guid}/shift-completion-readiness",
    "/api/supervisor/v1/machines/{machineId:guid}/declared-ideal-time",
    "/api/supervisor/v1/machines/{machineId:guid}/accepted-shift-production",
    "/api/supervisor/v1/machines/{machineId:guid}/quantity-source-cut",
    "/api/supervisor/v1/machines/{machineId:guid}/production-entries/{entryId:guid}/qualification-readiness",
    "/api/supervisor/v1/machines/{machineId:guid}/reviews",
    "/api/supervisor/v1/machines/{machineId:guid}/revision-reviews",
    "/api/supervisor/v1/machines/{machineId:guid}/downtime-reviews",
    "/api/supervisor/v1/machines/{machineId:guid}/downtime-explanations",
    "/api/supervisor/v1/machines/{machineId:guid}/entries/{entryId:guid}/revisions"
];
foreach (var route in supervisorReviewReadPaths)
{
    app.MapGet(route, async (HttpContext context, IConfiguration configuration,
        ReportingGateway gateway) =>
    {
        if (!AllowsSupervisorLocalGateway(context, configuration))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await gateway.ForwardAsync(context,
            context.Request.Path.Value!.TrimStart('/') + context.Request.QueryString.Value,
            HttpMethod.Get).ConfigureAwait(false);
    });
}

string[] supervisorReviewWritePaths =
[
    "/api/supervisor/v1/machines/{machineId:guid}/shift-completion",
    "/api/supervisor/v1/machines/{machineId:guid}/ideal-cycle-reviews",
    "/api/supervisor/v1/machines/{machineId:guid}/entries/{entryId:guid}/review",
    "/api/supervisor/v1/machines/{machineId:guid}/entries/{entryId:guid}/revisions",
    "/api/supervisor/v1/machines/{machineId:guid}/revisions/{revisionId:guid}/review",
    "/api/supervisor/v1/machines/{machineId:guid}/downtime-explanations/{explanationId:guid}/review",
    "/api/supervisor/v1/machines/{machineId:guid}/downtime-explanations"
];
foreach (var route in supervisorReviewWritePaths)
{
    app.MapPost(route, async (HttpContext context, IConfiguration configuration,
        ReportingGateway gateway) =>
    {
        if (!AllowsSupervisorLocalGateway(context, configuration))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await gateway.ForwardAsync(context,
            context.Request.Path.Value!.TrimStart('/') + context.Request.QueryString.Value,
            HttpMethod.Post).ConfigureAwait(false);
    });
}

static bool AllowsSupervisorLocalGateway(HttpContext context, IConfiguration configuration) =>
    SupervisorLocalGatewayConfiguration.IsEnabled(configuration, "SupervisorLocalEntry") &&
    SupervisorOperationalDashboardAccess.Allows(context, configuration);

// Read only the two explicit downtime reason collections.
foreach (var reasonPath in new[] { "/api/supervisor/v1/downtime-reasons", "/api/supervisor/v1/downtime-reasons/all" })
{
    app.MapGet(reasonPath, async (HttpContext context, IConfiguration configuration, ReportingGateway gateway) =>
    {
        if (!SupervisorLocalGatewayConfiguration.IsEnabled(configuration, "SupervisorLocalDowntimeReasons") ||
            !SupervisorOperationalDashboardAccess.Allows(context, configuration))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (!string.Equals(context.Request.Path.Value, reasonPath, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await gateway.ForwardAsync(context, reasonPath.TrimStart('/'), HttpMethod.Get)
            .ConfigureAwait(false);
    });
}

// Exact operational downtime reason routes; never expose arbitrary supervisor API paths.
app.MapMethods("/api/supervisor/v1/downtime-reasons/{reasonCode}",
    [HttpMethods.Put], async (HttpContext context, IConfiguration configuration,
        ReportingGateway gateway, string reasonCode) =>
{
    if (!SupervisorLocalGatewayConfiguration.IsEnabled(configuration, "SupervisorLocalDowntimeReasons") ||
        !SupervisorOperationalDashboardAccess.Allows(context, configuration))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    if (string.IsNullOrWhiteSpace(reasonCode) ||
        !string.Equals(context.Request.Path.Value,
            "/api/supervisor/v1/downtime-reasons/" + reasonCode, StringComparison.Ordinal))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    await gateway.ForwardAsync(context,
        "api/supervisor/v1/downtime-reasons/" + Uri.EscapeDataString(reasonCode),
        HttpMethod.Put).ConfigureAwait(false);
});

// Explicit Part Master routes only.
foreach (var partPath in new[] { "/api/admin/v1/parts", "/api/supervisor/v1/parts" })
{
    var methods = partPath == "/api/admin/v1/parts"
        ? new[] { HttpMethods.Get, HttpMethods.Put } : new[] { HttpMethods.Get };
    app.MapMethods(partPath, methods, async (HttpContext context, IConfiguration configuration, ReportingGateway gateway) =>
    {
        if (!configuration.GetValue<bool>("LocalPartMaster:EnableGateway") ||
            !SupervisorOperationalDashboardAccess.Allows(context, configuration))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (!string.Equals(context.Request.Path.Value, partPath, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await gateway.ForwardAsync(context, partPath.TrimStart('/') + context.Request.QueryString.Value,
            HttpMethods.IsPut(context.Request.Method) ? HttpMethod.Put : HttpMethod.Get).ConfigureAwait(false);
    });
}

// Explicit Operation Master routes only.
foreach (var operationPath in new[] { "/api/admin/v1/operations", "/api/supervisor/v1/operations" })
{
    var methods = operationPath == "/api/admin/v1/operations"
        ? new[] { HttpMethods.Get, HttpMethods.Put } : new[] { HttpMethods.Get };
    app.MapMethods(operationPath, methods, async (HttpContext context, IConfiguration configuration, ReportingGateway gateway) =>
    {
        if (!configuration.GetValue<bool>("LocalOperationMaster:EnableGateway") ||
            !SupervisorOperationalDashboardAccess.Allows(context, configuration))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (!string.Equals(context.Request.Path.Value, operationPath, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await gateway.ForwardAsync(context, operationPath.TrimStart('/') + context.Request.QueryString.Value,
            HttpMethods.IsPut(context.Request.Method) ? HttpMethod.Put : HttpMethod.Get).ConfigureAwait(false);
    });
}

// IIS must connect over loopback. Forwarded headers are not identity evidence;
// authentication and authorization remain the upstream API's responsibility.

app.MapGet("/health/live", () => Results.Ok(new
{
    status = "ok",
    service = "FactoryConnect.Dashboard"
}));

app.MapGet("/health/ready", (IWebHostEnvironment environment) =>
{
    var index = environment.WebRootFileProvider.GetFileInfo("index.html");
    return index.Exists
        ? Results.Ok(new { status = "ready", service = "FactoryConnect.Dashboard" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});

app.MapGet("/dashboard/config", async (IOptions<DashboardOptions> options, HttpContext context, IConfiguration configuration, ReportingGateway gateway) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var dashboard = options.Value;
    HashSet<Guid>? allowed = null;
    var scope = await gateway.ReadVisibleMachineScopeAsync(context);
    if (scope is not { Enforced: not null, MachineIds: not null } ||
        (configuration.GetValue<bool>("Administration:EnforceMachineAccess") && scope.Enforced != true))
        return (IResult)Results.Problem(statusCode: 403, title: "Machine configuration scope unavailable");
    if (scope.Enforced == true)
        allowed = scope.MachineIds.ToHashSet();
    var organization = scope.Organization;
    if (scope.Enforced == true && organization is not null &&
        (organization.Any(item => item is null || item.MachineId == Guid.Empty ||
            item.ProductionLineId == Guid.Empty || string.IsNullOrWhiteSpace(item.DisplayName) ||
            string.IsNullOrWhiteSpace(item.LineName)) ||
         organization.Select(item => item.MachineId).Distinct().Count() != organization.Length ||
         !scope.MachineIds.ToHashSet().SetEquals(organization.Select(item => item.MachineId))))
        return Results.Problem(statusCode: 403, title: "Machine organization scope unavailable");
    var metadata = scope.Enforced == true ? organization?.ToDictionary(item => item.MachineId) : null;
    var sources = dashboard.Sources
        .Where(source => allowed is null || allowed.Contains(source.MachineId))
        .OrderBy(static source => source.DisplayOrder)
        .ThenBy(static source => source.GroupName, StringComparer.Ordinal)
        .ThenBy(static source => source.DisplayName, StringComparer.Ordinal)
        .ThenBy(static source => source.MachineId)
        .ThenBy(static source => source.ProcessorId, StringComparer.Ordinal)
        .Select(source => new DashboardRuntimeSource(
            source.MachineId,
            source.ProcessorId,
            source.SiteId,
            source.ProductionLineId,
            metadata?.GetValueOrDefault(source.MachineId)?.DisplayName ?? source.DisplayName,
            metadata?.GetValueOrDefault(source.MachineId)?.LineName ?? source.GroupName,
            source.DisplayOrder))
        .ToArray();

    if (configuration.GetValue<bool>("Dashboard:SqlReportingSourcesEnabled"))
    {
        var discovered = scope.ReportingSources;
        if (allowed is null || metadata is null || discovered is null ||
            discovered.Any(source => source is null || !allowed.Contains(source.MachineId) ||
                string.IsNullOrWhiteSpace(source.ProcessorId) || string.IsNullOrWhiteSpace(source.SiteId) ||
                string.IsNullOrWhiteSpace(source.ProductionLineId) || string.IsNullOrWhiteSpace(source.DisplayName) ||
                string.IsNullOrWhiteSpace(source.GroupName)) ||
            discovered.Select(source => source.MachineId).Distinct().Count() != discovered.Length)
            return Results.Problem(statusCode: 403, title: "SQL reporting source scope unavailable");
        sources = discovered.OrderBy(source => source.GroupName, StringComparer.Ordinal)
            .ThenBy(source => source.DisplayName, StringComparer.Ordinal)
            .ThenBy(source => source.MachineId)
            .Select((source, index) => new DashboardRuntimeSource(source.MachineId, source.ProcessorId,
                source.SiteId, source.ProductionLineId, metadata[source.MachineId].DisplayName,
                metadata[source.MachineId].LineName, index,
                metadata[source.MachineId] is { CompanyName: { } company, SiteName: { } site, DepartmentName: { } department } item &&
                item.CompanyId != Guid.Empty && item.SiteId != Guid.Empty && item.DepartmentId != Guid.Empty &&
                !string.IsNullOrWhiteSpace(company) && !string.IsNullOrWhiteSpace(site) && !string.IsNullOrWhiteSpace(department)
                    ? new DashboardRuntimeOrganization(item.CompanyId, item.SiteId, item.DepartmentId,
                        item.ProductionLineId, company, site, department, item.LineName)
                    : null))
            .ToArray();
    }

    return Results.Ok(new DashboardRuntimeConfiguration(
        "/",
        checked((int)dashboard.RequestTimeout.TotalMilliseconds),
        sources,
        1,
        DashboardMachineProfileAdapter.Project(dashboard).Where(profile => allowed is null || allowed.Contains(profile.MachineId)).ToArray()));
});

app.MapPost('/' + shiftReportingPath, (HttpContext context, ReportingGateway gateway) =>
    ForwardExactReportingRouteAsync(context, gateway, shiftReportingPath));

app.MapPost('/' + productionDayReportingPath, (HttpContext context, ReportingGateway gateway) =>
    ForwardExactReportingRouteAsync(context, gateway, productionDayReportingPath));

app.MapPost('/' + productionDayShiftReportingPath, (HttpContext context, ReportingGateway gateway) =>
    ForwardExactReportingRouteAsync(context, gateway, productionDayShiftReportingPath));

// Explicit allowlist: only supported read-only reporting queries are forwarded.
foreach (var relativePath in new[]
{
    "api/reporting/v1/operational-metrics/production-lines/query",
    "api/reporting/v1/operational-metrics/factories/query",
    "api/reporting/v1/operational-metrics/historical-selected/query",
    "api/reporting/v1/operational-metrics/completion-qualified-selected/query",
    "api/reporting/v1/operational-metrics/historical-factories/query",
    "api/reporting/v1/operational-metrics/historical-machines/query",
    "api/reporting/v1/operational-metrics/completion-qualified-machines/query",
    "api/reporting/v1/operational-metrics/historical-lines/query",
    "api/reporting/v1/operational-metrics/historical-production/query",
    "api/reporting/v1/operational-metrics/historical-machine-quality/query",
    "api/reporting/v1/operational-metrics/historical-machines-availability-loss/query",
    "api/reporting/v1/operational-metrics/historical-lines-availability-loss/query",
    "api/reporting/v1/operational-metrics/historical-factories-availability-loss/query",
    "api/reporting/v1/operational-metrics/historical-machines-downtime/query",
    "api/reporting/v1/operational-metrics/historical-lines-downtime/query",
    "api/reporting/v1/operational-metrics/historical-factories-downtime/query"
})
{
    app.MapPost('/' + relativePath, (HttpContext context, ReportingGateway gateway) =>
        ForwardExactReportingRouteAsync(context, gateway, relativePath));
}

app.MapGet("/api/machines/v1/{machineId}/current-state", async (
    HttpContext context,
    string machineId,
    ReportingGateway gateway) =>
{
    var expectedPath = currentMachineStatePrefix + machineId + currentMachineStateSuffix;
    if (!string.Equals(context.Request.Path.Value, expectedPath, StringComparison.Ordinal))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    await gateway
        .ForwardAsync(context, expectedPath.TrimStart('/'), HttpMethod.Get)
        .ConfigureAwait(false);
});

app.MapPost("/api/machines/v1/{machineId}/activity/query", async (
    HttpContext context, string machineId, ReportingGateway gateway) =>
{
    var expectedPath = "/api/machines/v1/" + machineId + "/activity/query";
    if (!string.Equals(context.Request.Path.Value, expectedPath, StringComparison.Ordinal))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await gateway.ForwardAsync(context, expectedPath.TrimStart('/')).ConfigureAwait(false);
});

app.MapPost("/api/machines/v1/{machineId}/counter/query", async (
    HttpContext context, string machineId, ReportingGateway gateway) =>
{
    var expectedPath = "/api/machines/v1/" + machineId + "/counter/query";
    if (!string.Equals(context.Request.Path.Value, expectedPath, StringComparison.Ordinal))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await gateway.ForwardAsync(context, expectedPath.TrimStart('/')).ConfigureAwait(false);
});

app.Map("{*path:nonfile}", (HttpContext context, IWebHostEnvironment environment) =>
{
    var path = context.Request.Path;
    if (IsReservedPath(path))
    {
        return Results.NotFound();
    }

    if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
    {
        return Results.NotFound();
    }

    var index = environment.WebRootFileProvider.GetFileInfo("index.html");
    return index.Exists
        ? Results.File(index.PhysicalPath!, "text/html")
        : Results.NotFound();
});

app.Run();

static async Task ForwardExactReportingRouteAsync(
    HttpContext context,
    ReportingGateway gateway,
    string relativePath)
{
    var expectedPath = '/' + relativePath;
    if (!string.Equals(context.Request.Path.Value, expectedPath, StringComparison.Ordinal))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    await gateway.ForwardAsync(context, relativePath).ConfigureAwait(false);
}

static bool IsReservedPath(PathString path) =>
    path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase) ||
    path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ||
    path.StartsWithSegments("/dashboard", StringComparison.OrdinalIgnoreCase) ||
    path.StartsWithSegments("/config", StringComparison.OrdinalIgnoreCase) ||
    path.StartsWithSegments("/configuration", StringComparison.OrdinalIgnoreCase);

public partial class Program;

