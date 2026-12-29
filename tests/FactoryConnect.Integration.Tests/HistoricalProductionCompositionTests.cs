using FactoryConnect.Abstractions;
using FactoryConnect.Api.Reporting;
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

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(null, null, null)]
    [InlineData(null, null, true)]
    [InlineData(false, null, null)]
    [InlineData(null, false, null)]
    public void CompatibleReportingModesResolveTogether(bool? published, bool? downtime, bool? shadow)
    {
        using var provider = CreateReportingProvider(
            "Server=unused;Database=unused;Integrated Security=True", published, downtime, shadow);

        Assert.IsType<OperationalMetricReportReader>(provider.GetRequiredService<IOperationalMetricReportReader>());
        Assert.IsType<ProductionDayShiftOperationalMetricReader>(provider.GetRequiredService<IProductionDayShiftOperationalMetricReader>());
        Assert.IsType<ProductionDayShiftOperationalMetricQueryReader>(provider.GetRequiredService<IProductionDayShiftOperationalMetricQueryReader>());
        Assert.IsType<SqlServerOperationalMetricReportingQueryProvider>(provider.GetRequiredService<IOperationalMetricReportingQueryProvider>());
        Assert.IsType<DowntimeReportReader>(provider.GetRequiredService<DowntimeReportReader>());
        Assert.IsType<ProductionLineOeeReader>(provider.GetRequiredService<ProductionLineOeeReader>());
        Assert.IsType<AvailabilityLossReportReader>(provider.GetRequiredService<AvailabilityLossReportReader>());
        Assert.IsType<QualityRejectionReportReader>(provider.GetRequiredService<QualityRejectionReportReader>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(null)]
    public void PublishedCandidateRemainsIncompatibleWithShadow(bool? downtime)
    {
        using var provider = CreateReportingProvider(
            "Server=unused;Database=unused;Integrated Security=True", true, downtime, true);
        Assert.Throws<ArgumentException>(() => provider.GetRequiredService<IOperationalMetricReportingQueryProvider>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void StatusAwareDowntimeRemainsIncompatibleWithShadow(bool? published)
    {
        using var provider = CreateReportingProvider(
            "Server=unused;Database=unused;Integrated Security=True", published, true, true);
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<DowntimeReportReader>());
    }

    internal static ServiceProvider CreateReportingProvider(
        string connectionString, bool? published, bool? downtime, bool? shadow)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Persistence:Provider"] = "SqlServer",
            ["PersistenceProviders:SqlServer:ConnectionString"] = connectionString
        };
        if (published.HasValue)
            settings["PersistenceProviders:SqlServer:ReportingPublishedCandidate"] = published.Value.ToString();
        if (downtime.HasValue)
            settings["PersistenceProviders:SqlServer:ReportingStatusAwareDowntime"] = downtime.Value.ToString();
        if (shadow.HasValue)
            settings["PersistenceProviders:SqlServer:ReportingShadowVerification"] = shadow.Value.ToString();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddSqlServerPersistenceProvider(configuration.GetSection(SqlServerPersistenceOptions.SectionName));
        services.AddFactoryConnectPersistence(configuration,
            PersistenceProviderCapabilities.OperationalMetricReportingQuery |
            PersistenceProviderCapabilities.OperationalMetricProjectionQuery |
            PersistenceProviderCapabilities.MachineShiftOccurrenceRoster);
        services.AddFactoryConnectOperationalMetricReporting();
        return services.BuildServiceProvider();
    }
}
