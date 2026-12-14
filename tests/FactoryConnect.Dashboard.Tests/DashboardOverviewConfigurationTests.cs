using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryConnect.Dashboard.Tests;

[Collection(DashboardHostTestGroup.Name)]
public sealed class DashboardOverviewConfigurationTests
{
    private static readonly string[] ExpectedDisplayNames = ["Machine D", "Machine A", "Machine B", "Machine C"];
    private static readonly int[] ExpectedDisplayOrders = [5, 10, 10, 20];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(50)]
    public async Task RuntimeConfigurationPreservesArbitraryConfiguredPopulation(int sourceCount)
    {
        await using var factory = CreateFactory(CreateSources(sourceCount));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/dashboard/config");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        var sources = document.RootElement.GetProperty("sources").EnumerateArray().ToArray();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(sourceCount, sources.Length);

        for (var index = 0; index < sources.Length; index++)
        {
            var sourceNumber = index + 1;
            Assert.Equal($"processor-{sourceNumber:D2}", sources[index].GetProperty("processorId").GetString());
            Assert.Equal($"site-{sourceNumber:D2}", sources[index].GetProperty("siteId").GetString());
            Assert.Equal($"production-line-{sourceNumber:D2}", sources[index].GetProperty("productionLineId").GetString());
        }
    }

    [Fact]
    public async Task RuntimeConfigurationOrdersSourcesByConfiguredPresentationOrderWithStableTies()
    {
        var values = BaseOverrides();
        AddSource(values, 0, "00000000-0000-0000-0000-000000000003", "processor-c", "site-c", "production-line-c", "Machine C", "Line 2", 20);
        AddSource(values, 1, "00000000-0000-0000-0000-000000000002", "processor-b", "site-b", "production-line-b", "Machine B", "Line 1", 10);
        AddSource(values, 2, "00000000-0000-0000-0000-000000000001", "processor-a", "site-a", "production-line-a", "Machine A", "Line 1", 10);
        AddSource(values, 3, "00000000-0000-0000-0000-000000000004", "processor-d", "site-d", "production-line-d", "Machine D", null, 5);

        await using var factory = CreateFactory(values);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/dashboard/config");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        var sources = document.RootElement.GetProperty("sources").EnumerateArray().ToArray();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var displayNames = sources
            .Select(static source => source.GetProperty("displayName").GetString() ?? string.Empty)
            .ToArray();
        Assert.Equal(ExpectedDisplayNames, displayNames);
        Assert.Equal(ExpectedDisplayOrders, sources.Select(static source => source.GetProperty("displayOrder").GetInt32()).ToArray());
        Assert.Equal("site-d", sources[0].GetProperty("siteId").GetString());
        Assert.Equal("production-line-d", sources[0].GetProperty("productionLineId").GetString());
        Assert.Equal("processor-d", sources[0].GetProperty("processorId").GetString());
        Assert.Equal("site-a", sources[1].GetProperty("siteId").GetString());
        Assert.Equal("production-line-a", sources[1].GetProperty("productionLineId").GetString());
        Assert.Equal("processor-a", sources[1].GetProperty("processorId").GetString());
        Assert.Null(sources[0].GetProperty("groupName").GetString());
        Assert.Equal("Line 1", sources[1].GetProperty("groupName").GetString());
        Assert.NotEqual(sources[1].GetProperty("groupName").GetString(), sources[1].GetProperty("productionLineId").GetString());
    }

    [Fact]
    public async Task RuntimeProfileProjectionIsVersionedAdditiveAndDoesNotExposeUpstreamSecrets()
    {
        var values = CreateSources(1);
        const string prefix = "Dashboard:MachineProfiles:0:";
        values[prefix + "MachineId"] = GuidFromIndex(1).ToString();
        values[prefix + "ProfileId"] = "digital";
        values[prefix + "ProfileVersion"] = "1";
        values[prefix + "IntegrationCategoryId"] = "digital";
        values[prefix + "ApprovalReference"] = "factory-signal-confirmation";
        values[prefix + "EffectiveFrom"] = "2026-10-01T00:00:00Z";
        values[prefix + "StoppedLabel"] = "Machine OFF";
        values[prefix + "FaultLabel"] = "Alarm";
        values[prefix + "Capabilities:0:Key"] = "operational-state";
        values[prefix + "Capabilities:0:Support"] = "supported";
        values[prefix + "Capabilities:0:Qualification"] = "qualified";
        values["ConnectionStrings:Factory"] = "Password=must-not-project";
        await using var factory = CreateFactory(values);
        using var client = factory.CreateClient();
        var json = await client.GetStringAsync("/dashboard/config");
        using var document = JsonDocument.Parse(json);
        Assert.Equal(1, document.RootElement.GetProperty("machineProfileSchemaVersion").GetInt32());
        var profile = Assert.Single(document.RootElement.GetProperty("machineProfiles").EnumerateArray());
        Assert.Equal("Machine OFF", profile.GetProperty("stoppedLabel").GetString());
        Assert.Equal("Alarm", profile.GetProperty("faultLabel").GetString());
        Assert.DoesNotContain("must-not-project", json, StringComparison.Ordinal);
        Assert.DoesNotContain("factory-server", json, StringComparison.Ordinal);
    }


    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AuthorizedOrganizationGroupingPreservesReportingKeys(bool restricted, bool inconsistent)
    {
        var values = CreateSources(2);
        values["Administration:EnforceMachineAccess"] = "true";
        var ids = restricted ? new[] { GuidFromIndex(1) } : new[] { GuidFromIndex(1), GuidFromIndex(2) };
        var organization = (inconsistent ? ids.Take(1) : ids.AsEnumerable()).Select(id => new
        {
            machineId = id,
            companyId = GuidFromIndex(10),
            siteId = GuidFromIndex(11),
            departmentId = GuidFromIndex(12),
            productionLineId = GuidFromIndex(13),
            displayName = id == GuidFromIndex(1) ? "GG-003" : "MOXA-001",
            lineName = "Line - 1"
        }).ToArray();
        var payload = JsonSerializer.Serialize(new { enforced = true, machineIds = ids, organization });
        await using var factory = CreateFactory(values).WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IHttpClientFactory>(new OrganizationScopeFactory(payload))));
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/dashboard/config");
        if (inconsistent)
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            return;
        }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        var sources = document.RootElement.GetProperty("sources").EnumerateArray().ToArray();
        Assert.Equal(ids.Length, sources.Length);
        for (var index = 0; index < sources.Length; index++)
        {
            var source = sources[index];
            Assert.Equal(ids[index], source.GetProperty("machineId").GetGuid());
            Assert.Equal(index == 0 ? "GG-003" : "MOXA-001", source.GetProperty("displayName").GetString());
            Assert.Equal("Line - 1", source.GetProperty("groupName").GetString());
            Assert.Equal($"processor-{index + 1:D2}", source.GetProperty("processorId").GetString());
            Assert.Equal($"site-{index + 1:D2}", source.GetProperty("siteId").GetString());
            Assert.Equal($"production-line-{index + 1:D2}", source.GetProperty("productionLineId").GetString());
        }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("empty")]
    [InlineData("missing")]
    [InlineData("unauthorized")]
    [InlineData("duplicate")]
    public async Task SqlDiscoveryDoesNotFallBackToConfiguredSources(string scenario)
    {
        var values = CreateSources(2);
        values["Dashboard:SqlReportingSourcesEnabled"] = "true";
        values["Administration:EnforceMachineAccess"] = "true";
        var id = GuidFromIndex(1);
        var organization = new[] { new
        {
            machineId = id, companyId = GuidFromIndex(10), siteId = GuidFromIndex(11),
            departmentId = GuidFromIndex(12), productionLineId = GuidFromIndex(13),
            displayName = "SQL machine", lineName = "SQL line"
        } };
        var source = new
        {
            machineId = scenario == "unauthorized" ? GuidFromIndex(2) : id,
            processorId = "durable-processor", siteId = "historical-site",
            productionLineId = "historical-line", displayName = "Discovered machine", groupName = "Discovered line"
        };
        var reportingSources = scenario switch
        {
            "missing" => null,
            "empty" => new[] { source }.Take(0).ToArray(),
            "duplicate" => new[] { source, source },
            _ => new[] { source }
        };
        var payload = JsonSerializer.Serialize(new { enforced = true, machineIds = new[] { id }, organization, reportingSources });
        await using var factory = CreateFactory(values).WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IHttpClientFactory>(new OrganizationScopeFactory(payload))));
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/dashboard/config");
        if (scenario is "missing" or "unauthorized" or "duplicate")
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            return;
        }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        var sources = document.RootElement.GetProperty("sources").EnumerateArray().ToArray();
        if (scenario == "empty")
        {
            Assert.Empty(sources);
            return;
        }
        var result = Assert.Single(sources);
        Assert.Equal(id, result.GetProperty("machineId").GetGuid());
        Assert.Equal("durable-processor", result.GetProperty("processorId").GetString());
        Assert.Equal("historical-site", result.GetProperty("siteId").GetString());
        Assert.Equal("historical-line", result.GetProperty("productionLineId").GetString());
        Assert.Equal("SQL machine", result.GetProperty("displayName").GetString());
        Assert.Equal("SQL line", result.GetProperty("groupName").GetString());
    }

    private sealed class OrganizationScopeFactory(string payload) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new OrganizationScopeHandler(payload));
    }

    private sealed class OrganizationScopeHandler(string payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
            });
    }

    private static WebApplicationFactory<Program> CreateFactory(Dictionary<string, string?> values) =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services => services.AddSingleton<IHttpClientFactory, UnrestrictedScopeTestClientFactory>());
                builder.UseEnvironment(Environments.Development);
                builder.ConfigureAppConfiguration((_, configuration) =>
                {
                    configuration.Sources.Clear();
                    configuration.AddInMemoryCollection(values);
                });
            });

    private static Dictionary<string, string?> CreateSources(int count)
    {
        var values = BaseOverrides();
        for (var index = 0; index < count; index++)
        {
            AddSource(
                values,
                index,
                GuidFromIndex(index + 1).ToString(),
                $"processor-{index + 1:D2}",
                $"site-{index + 1:D2}",
                $"production-line-{index + 1:D2}",
                $"Machine {index + 1:D2}",
                $"Line {(index % 4) + 1}",
                index);
        }

        return values;
    }

    private static Dictionary<string, string?> BaseOverrides() => new(StringComparer.Ordinal)
    {
        ["Dashboard:ReportingApiBaseAddress"] = "http://factory-server:5080",
        ["Dashboard:RequestTimeout"] = "00:00:30"
    };

    private static void AddSource(
        Dictionary<string, string?> values,
        int index,
        string machineId,
        string processorId,
        string siteId,
        string productionLineId,
        string displayName,
        string? groupName,
        int displayOrder)
    {
        var prefix = $"Dashboard:Sources:{index}";
        values[$"{prefix}:MachineId"] = machineId;
        values[$"{prefix}:ProcessorId"] = processorId;
        values[$"{prefix}:SiteId"] = siteId;
        values[$"{prefix}:ProductionLineId"] = productionLineId;
        values[$"{prefix}:DisplayName"] = displayName;
        values[$"{prefix}:GroupName"] = groupName;
        values[$"{prefix}:DisplayOrder"] = displayOrder.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Guid GuidFromIndex(int value) =>
        Guid.Parse($"00000000-0000-0000-0000-{value:D12}");
}
