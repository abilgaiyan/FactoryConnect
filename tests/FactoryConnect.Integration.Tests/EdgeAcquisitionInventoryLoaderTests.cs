using FactoryConnect.Edge;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryConnect.Integration.Tests;

public sealed class EdgeAcquisitionInventoryLoaderTests
{
    [Fact]
    public async Task DisabledInventoryDoesNotRequireSql()
    {
        Assert.Null(await EdgeAcquisitionInventoryLoader.LoadAsync(
            new ConfigurationBuilder().Build(), CancellationToken.None));
    }

    [Theory]
    [InlineData(null, "00000000-0000-0000-0000-000000000001", "00:00:01")]
    [InlineData("unused", null, "00:00:01")]
    [InlineData("unused", "invalid", "00:00:01")]
    [InlineData("unused", "00000000-0000-0000-0000-000000000000", "00:00:01")]
    [InlineData("unused", "00000000-0000-0000-0000-000000000001", null)]
    [InlineData("unused", "00000000-0000-0000-0000-000000000001", "invalid")]
    [InlineData("unused", "00000000-0000-0000-0000-000000000001", "00:00:00")]
    [InlineData("unused", "00000000-0000-0000-0000-000000000001", "-00:00:01")]
    public async Task InvalidPrerequisitesFailBeforeConnecting(string? connection, string? site, string? polling)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Edge:SqlAcquisitionInventoryEnabled"] = "true",
            ["PersistenceProviders:SqlServer:ConnectionString"] = connection,
            ["Edge:OrganizationSiteId"] = site,
            ["MTConnect:PollingInterval"] = polling
        }).Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EdgeAcquisitionInventoryLoader.LoadAsync(configuration, CancellationToken.None));
    }

    [Theory]
    [InlineData("Api", "Edge")]
    [InlineData("Edge", "Api")]
    public async Task InventoryActivationIsIndependentAndFailsClosed(string selected, string other)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{selected}:SqlAcquisitionInventoryEnabled"] = "true",
            ["MTConnect:MachineId"] = "00000000-0000-0000-0000-000000000001",
            ["MTConnect:BaseUri"] = "http://localhost:5001",
            ["MTConnect:DeviceKey"] = "test",
            ["MTConnect:FromSequence"] = "1",
            ["MTConnect:PollingInterval"] = "00:00:01"
        }).Build();
        Assert.Single(MtConnectMachineInventory.FromConfiguration(configuration).Machines);
        Assert.Null(await EdgeAcquisitionInventoryLoader.LoadAsync(configuration, CancellationToken.None, other));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EdgeAcquisitionInventoryLoader.LoadAsync(configuration, CancellationToken.None, selected));
    }

    [Fact]
    public void SelectedSqlInventoryCannotFallBackToValidLegacyMachine()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Edge:SqlAcquisitionInventoryEnabled"] = "true",
            ["MTConnect:MachineId"] = "00000000-0000-0000-0000-000000000001",
            ["MTConnect:BaseUri"] = "http://localhost:5001",
            ["MTConnect:DeviceKey"] = "test",
            ["MTConnect:FromSequence"] = "1",
            ["MTConnect:PollingInterval"] = "00:00:01"
        }).Build();
        Assert.Single(MtConnectMachineInventory.FromConfiguration(configuration).Machines);
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() =>
            services.AddFactoryConnectEdgeApplication(configuration));
        Assert.Empty(services);
    }
}
