using FactoryConnect.Core.Metrics;
using FactoryConnect.Persistence;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryConnect.Integration.Tests;

public sealed class HistoricalProductionCompositionTests
{
    [Fact]
    public void SqlProviderResolvesHistoricalProductionServices()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "SqlServer",
                    ["PersistenceProviders:SqlServer:ConnectionString"] =
                        "Server=unused;Database=unused;Integrated Security=True"
                })
            .Build();

        var services = new ServiceCollection();

        services.AddSqlServerPersistenceProvider(
            configuration.GetSection(
                SqlServerPersistenceOptions.SectionName));

        services.AddFactoryConnectPersistence(configuration);

        using var provider = services.BuildServiceProvider();

        var reader = provider.GetRequiredService<
            IHistoricalProductionEvidenceReader>();

        Assert.IsType<
            SqlServerHistoricalProductionEvidenceReader>(reader);

        Assert.Same(
            reader,
            provider.GetRequiredService<
                IHistoricalProductionEvidenceReader>());

        var reporting = provider.GetRequiredService<
            HistoricalProductionReportingService>();

        Assert.Same(
            reporting,
            provider.GetRequiredService<
                HistoricalProductionReportingService>());
    }
}
