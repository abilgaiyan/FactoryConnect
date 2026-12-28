using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FactoryConnect.Dashboard.Tests;

public sealed class DashboardGatewayRouteTests
{
    [Theory]
    [InlineData(
        "/api/reporting/v1/operational-metrics/shifts/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/shifts/query")]
    [InlineData(
        "/api/reporting/v1/operational-metrics/production-days/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/production-days/query")]
    [InlineData(
        "/api/reporting/v1/operational-metrics/production-day-shifts/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/production-day-shifts/query")]
    [InlineData("/api/reporting/v1/operational-metrics/production-lines/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/production-lines/query")]
    [InlineData("/api/reporting/v1/operational-metrics/factories/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/factories/query")]
    [InlineData("/api/reporting/v1/operational-metrics/completion-qualified-selected/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/completion-qualified-selected/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-factories/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-factories/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-machines/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-machines/query")]
    [InlineData("/api/reporting/v1/operational-metrics/completion-qualified-machines/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/completion-qualified-machines/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-lines/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-lines/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-production/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-production/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-machine-quality/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-machine-quality/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-machines-availability-loss/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-machines-availability-loss/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-lines-availability-loss/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-lines-availability-loss/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-factories-availability-loss/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-factories-availability-loss/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-machines-downtime/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-machines-downtime/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-lines-downtime/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-lines-downtime/query")]
    [InlineData("/api/reporting/v1/operational-metrics/historical-factories-downtime/query",
        "/factoryconnect/api/reporting/v1/operational-metrics/historical-factories-downtime/query")]
    public async Task ExactReportingRouteForwardsToConfiguredUpstreamPath(
        string dashboardPath,
        string expectedUpstreamPath)
    {
        var requestBytes = Encoding.UTF8.GetBytes("{\"sources\":[]}");
        var responseBytes = Encoding.UTF8.GetBytes("{\"items\":[]}");
        string? observedPath = null;
        byte[]? observedBytes = null;

        using var upstream = new StubHttpClientFactory(async (request, cancellationToken) =>
        {
            observedPath = request.RequestUri?.AbsolutePath;
            observedBytes = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            var response = new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new ByteArrayContent(responseBytes)
            };
            response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
            return response;
        });
        await using var factory = CreateFactory(upstream);
        using var client = factory.CreateClient();
        using var content = new ByteArrayContent(requestBytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");

        using var response = await client.PostAsync(dashboardPath, content);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(expectedUpstreamPath, observedPath);
        Assert.Equal(requestBytes, observedBytes);
        Assert.Equal(responseBytes, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task ProductionDayShiftRoutePreservesProblemDetailsResponse()
    {
        const string dashboardPath = "/api/reporting/v1/operational-metrics/production-day-shifts/query";
        var responseBytes = Encoding.UTF8.GetBytes("{\"type\":\"urn:factoryconnect:problem:reporting:production-day-shift-roster-coverage-required\",\"status\":409}");

        using var upstream = new StubHttpClientFactory((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new ByteArrayContent(responseBytes)
            };
            response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/problem+json");
            return Task.FromResult(response);
        });
        await using var factory = CreateFactory(upstream);
        using var client = factory.CreateClient();
        using var content = new StringContent("{}", Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(dashboardPath, content);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(responseBytes, await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("/api/supervisor/v1/downtime-reasons")]
    [InlineData("/api/supervisor/v1/downtime-reasons/all")]
    public async Task DowntimeReasonReadsRejectForwardedRequests(string path)
    {
        using var upstream = new StubHttpClientFactory((_, _) =>
            throw new InvalidOperationException("Forwarded request must not reach upstream"));
        await using var factory = CreateFactory(upstream).WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["SupervisorLocalDowntimeReasons:EnableGateway"] = "true"
                })));
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("Forwarded", "for=192.0.2.1");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/supervisor/v1/downtime-reasons")]
    [InlineData("/api/supervisor/v1/downtime-reasons/all")]
    public async Task DowntimeReasonReadsRequireGatewayOptIn(string path)
    {
        using var upstream = new StubHttpClientFactory((_, _) =>
            throw new InvalidOperationException("Disabled gateway must not reach upstream"));
        await using var factory = CreateFactory(upstream);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/admin/v1/roles")]
    [InlineData("GET", "/api/admin/v1/permissions")]
    [InlineData("GET", "/api/admin/v1/verification/requests/11111111-1111-1111-1111-111111111111")]
    [InlineData("POST", "/api/admin/v1/verification/requests/11111111-1111-1111-1111-111111111111/cancel")]
    [InlineData("POST", "/api/admin/v1/verification/requests")]
    [InlineData("GET", "/api/admin/v1/verification/attempts")]
    [InlineData("POST", "/api/admin/v1/roles")]
    [InlineData("PUT", "/api/admin/v1/roles/11111111-1111-1111-1111-111111111111")]
    [InlineData("PUT", "/api/admin/v1/roles/11111111-1111-1111-1111-111111111111/permissions")]
    [InlineData("PUT", "/api/admin/v1/users/11111111-1111-1111-1111-111111111111/roles/11111111-1111-1111-1111-111111111111")]
    [InlineData("DELETE", "/api/admin/v1/users/11111111-1111-1111-1111-111111111111/roles/11111111-1111-1111-1111-111111111111")]
    [InlineData("GET", "/api/admin/v1/users/11111111-1111-1111-1111-111111111111/roles")]
    [InlineData("GET", "/api/admin/v1/roles/11111111-1111-1111-1111-111111111111/permissions")]
    [InlineData("GET", "/api/admin/v1/audit/organization")]
    [InlineData("GET", "/api/admin/v1/audit/machine-access")]
    [InlineData("GET", "/api/admin/v1/audit")]
    [InlineData("GET", "/api/admin/v1/organization/companies")]
    [InlineData("GET", "/api/admin/v1/organization/sites")]
    [InlineData("GET", "/api/admin/v1/organization/departments")]
    [InlineData("GET", "/api/admin/v1/organization/production-lines")]
    [InlineData("GET", "/api/admin/v1/organization/machines")]
    [InlineData("POST", "/api/admin/v1/organization/companies")]
    [InlineData("PUT", "/api/admin/v1/organization/companies/11111111-1111-1111-1111-111111111111")]
    [InlineData("POST", "/api/admin/v1/organization/sites")]
    [InlineData("PUT", "/api/admin/v1/organization/sites/11111111-1111-1111-1111-111111111111")]
    [InlineData("POST", "/api/admin/v1/organization/departments")]
    [InlineData("PUT", "/api/admin/v1/organization/departments/11111111-1111-1111-1111-111111111111")]
    [InlineData("POST", "/api/admin/v1/organization/production-lines")]
    [InlineData("PUT", "/api/admin/v1/organization/production-lines/11111111-1111-1111-1111-111111111111")]
    [InlineData("POST", "/api/admin/v1/organization/machines")]
    [InlineData("PUT", "/api/admin/v1/organization/machines/11111111-1111-1111-1111-111111111111")]
    [InlineData("PUT", "/api/admin/v1/users/11111111-1111-1111-1111-111111111111/machines/11111111-1111-1111-1111-111111111111")]
    [InlineData("DELETE", "/api/admin/v1/users/11111111-1111-1111-1111-111111111111/machines/11111111-1111-1111-1111-111111111111")]
    [InlineData("GET", "/api/admin/v1/users/11111111-1111-1111-1111-111111111111/machines")]
    [InlineData("GET", "/api/admin/v1/sites/11111111-1111-1111-1111-111111111111/planning-schedules")]
    [InlineData("POST", "/api/admin/v1/sites/11111111-1111-1111-1111-111111111111/planning-schedules")]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/acquisition-master")]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/acquisition-master")]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/signal-master")]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/signal-master")]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/quantity-master")]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/quantity-master")]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/production-context-master")]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/production-context-master")]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/cnc-counter-binding")]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/cnc-counter-binding")]
    [InlineData("POST", "/api/admin/v1/bootstrap/machines/preview")]
    [InlineData("POST", "/api/admin/v1/bootstrap/machines/import")]
    [InlineData("POST", "/api/admin/v1/bootstrap/organization/import")]
    [InlineData("POST", "/api/admin/v1/bootstrap/planning/import")]
    public async Task AdministrationRoutePreservesRequestAndUpstreamDenial(string method, string path)
    {
        var target = path + "?page=2&pageSize=25";
        var calls = 0;
        using var upstream = new StubHttpClientFactory(async (request, cancellationToken) =>
        {
            calls++;
            Assert.Equal(method, request.Method.Method);
            Assert.Equal("/factoryconnect" + target, request.RequestUri?.PathAndQuery);
            Assert.Equal("fc1.session=test-session", Assert.Single(request.Headers.GetValues("Cookie")));
            Assert.Equal("test-intent", Assert.Single(request.Headers.GetValues("X-FC-Request")));
            if (method is "POST" or "PUT")
                Assert.Equal("{}", await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        });
        await using var factory = CreateFactory(upstream);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), target);
        request.Headers.TryAddWithoutValidation("Cookie", "fc1.session=test-session");
        request.Headers.TryAddWithoutValidation("X-FC-Request", "test-intent");
        if (method is "POST" or "PUT")
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("GET", "/api/admin/v1/sites/11111111-1111-1111-1111-111111111111/planning-schedules", 200)]
    [InlineData("POST", "/api/admin/v1/sites/11111111-1111-1111-1111-111111111111/planning-schedules", 200)]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/acquisition-master", 200)]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/acquisition-master", 200)]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/signal-master", 200)]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/signal-master", 200)]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/quantity-master", 200)]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/quantity-master", 200)]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/production-context-master", 200)]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/production-context-master", 200)]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/cnc-counter-binding", 200)]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/cnc-counter-binding", 200)]
    [InlineData("POST", "/api/admin/v1/bootstrap/machines/preview", 200)]
    [InlineData("POST", "/api/admin/v1/bootstrap/machines/import", 200)]
    [InlineData("POST", "/api/admin/v1/bootstrap/organization/import", 200)]
    [InlineData("POST", "/api/admin/v1/bootstrap/planning/import", 200)]
    [InlineData("POST", "/api/admin/v1/sites/11111111-1111-1111-1111-111111111111/planning-schedules", 400)]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/acquisition-master", 409)]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/signal-master", 401)]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/quantity-master", 404)]
    public async Task PlanningAndMachineAdministrationPreservesUpstreamResponse(string method, string path, int status)
    {
        const string payload = "{\"reason\":\"upstream-response\"}";
        var calls = 0;
        using var upstream = new StubHttpClientFactory((request, _) =>
        {
            calls++;
            Assert.Equal(method, request.Method.Method);
            Assert.Equal("/factoryconnect" + path, request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        });
        await using var factory = CreateFactory(upstream);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(payload, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("DELETE", "/api/admin/v1/sites/11111111-1111-1111-1111-111111111111/planning-schedules")]
    [InlineData("PUT", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/signal-master")]
    [InlineData("GET", "/api/admin/v1/machines/not-a-guid/acquisition-master")]
    [InlineData("GET", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/unknown-master")]
    [InlineData("POST", "/api/admin/v1/machines/11111111-1111-1111-1111-111111111111/quantity-master/extra")]
    [InlineData("GET", "/api/admin/v1/bootstrap/machines/import")]
    [InlineData("POST", "/api/admin/v1/bootstrap/unknown/import")]
    [InlineData("POST", "/api/admin/v1/verification/requests/not-a-guid/cancel")]
    [InlineData("POST", "/api/admin/v1/verification/requests/run")]
    [InlineData("POST", "/api/admin/v1/verification/attempts/run")]
    public async Task UnlistedAdministrationRequestsNeverReachUpstream(string method, string path)
    {
        using var upstream = new StubHttpClientFactory((_, _) =>
            throw new InvalidOperationException("Unlisted administration request must not reach upstream"));
        await using var factory = CreateFactory(upstream);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(false, false, true, 200, 1)]
    [InlineData(false, true, true, 200, 0)]
    [InlineData(true, true, true, 200, 0)]
    [InlineData(true, false, true, 403, 0)]
    [InlineData(false, false, false, 403, 0)]
    public async Task RuntimeConfigurationUsesAuthoritativeUpstreamScope(
        bool localEnforcement, bool upstreamEnforcement, bool available, int status, int count)
    {
        using var upstream = new StubHttpClientFactory((request, _) =>
        {
            Assert.Equal("/factoryconnect/api/auth/v1/visible-machines", request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(available ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent(upstreamEnforcement
                    ? "{\"enforced\":true,\"machineIds\":[]}"
                    : "{\"enforced\":false,\"machineIds\":[]}", Encoding.UTF8, "application/json")
            });
        });
        await using var factory = CreateFactory(upstream).WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Administration:EnforceMachineAccess"] = localEnforcement.ToString()
                })));
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/dashboard/config");
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        if (status == 200)
        {
            using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(count, json.RootElement.GetProperty("sources").GetArrayLength());
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(IHttpClientFactory upstream) =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(Environments.Development);
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
                    {
                        ["Dashboard:ReportingApiBaseAddress"] = "http://factory-server:5080/factoryconnect/",
                        ["Dashboard:RequestTimeout"] = "00:00:30",
                        ["Dashboard:Sources:0:MachineId"] = "11111111-1111-1111-1111-111111111111",
                        ["Dashboard:Sources:0:ProcessorId"] = "operational-metrics",
                        ["Dashboard:Sources:0:SiteId"] = "plant-1",
                        ["Dashboard:Sources:0:ProductionLineId"] = "line-1",
                        ["Dashboard:Sources:0:DisplayName"] = "Machine 1"
                    }));
                builder.ConfigureServices(services => services.AddSingleton(upstream));
            });

    private sealed class StubHttpClientFactory : IHttpClientFactory, IDisposable
    {
        private readonly HttpClient client;

        public StubHttpClientFactory(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        {
            client = new HttpClient(new StubHandler(send))
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        public HttpClient CreateClient(string name)
        {
            Assert.Equal(ReportingGateway.ClientName, name);
            return client;
        }

        public void Dispose() => client.Dispose();
    }

    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
