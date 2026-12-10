using FactoryConnect.Edge;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Integration.Tests;

public sealed class EdgePlanningSnapshotLoaderTests
{
    [Fact]
    public async Task DisabledPlanningDoesNotRequireSqlOrLegacyPlanning()
    {
        var configuration = new ConfigurationBuilder().Build();
        Assert.Null(await EdgePlanningSnapshotLoader.LoadAsync(configuration, CancellationToken.None));
    }

    [Fact]
    public async Task AcquisitionOnlyDoesNotLoadPlanning()
    {
        var configuration = Build(new Dictionary<string, string?>
        {
            ["Edge:SqlPlanningEnabled"] = "true",
            ["Edge:AcquisitionOnly"] = "true"
        });
        Assert.Null(await EdgePlanningSnapshotLoader.LoadAsync(configuration, CancellationToken.None));
    }

    [Fact]
    public async Task EnabledPlanningRequiresSqlConnection()
    {
        var configuration = Build(new Dictionary<string, string?>
        {
            ["Edge:SqlPlanningEnabled"] = "true"
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EdgePlanningSnapshotLoader.LoadAsync(configuration, CancellationToken.None));
    }

    [Fact]
    public async Task EnabledPlanningRequiresExplicitBusinessDate()
    {
        var configuration = Build(new Dictionary<string, string?>
        {
            ["Edge:SqlPlanningEnabled"] = "true",
            ["PersistenceProviders:SqlServer:ConnectionString"] = "unused"
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EdgePlanningSnapshotLoader.LoadAsync(configuration, CancellationToken.None));
    }

    [Fact]
    public async Task EnabledPlanningRequiresExplicitSiteMappingBeforeConnecting()
    {
        var configuration = Build(new Dictionary<string, string?>
        {
            ["Edge:SqlPlanningEnabled"] = "true",
            ["PersistenceProviders:SqlServer:ConnectionString"] = "unused",
            ["Edge:SqlPlanningBusinessDate"] = "2027-01-01",
            ["ProductionProcessing:BatchSize"] = "100"
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EdgePlanningSnapshotLoader.LoadAsync(configuration, CancellationToken.None));
    }

    private static IConfigurationRoot Build(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
