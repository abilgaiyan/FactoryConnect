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

        AssertReportingReaders(provider);
    }

    [Theory]
    [InlineData("Optimized")]
    [InlineData("Strict")]
    [InlineData("Shadow")]
    public void NamedReportingModesResolveTogether(string mode)
    {
        using var provider = CreateReportingProvider(
            "Server=unused;Database=unused;Integrated Security=True", null, null, null, mode);
        AssertReportingReaders(provider);
    }

    private static void AssertReportingReaders(ServiceProvider provider)
    {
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
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IOperationalMetricReportingQueryProvider>());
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

    [Theory]
    [InlineData(null, null, null, null, false, true, true)]
    [InlineData(null, null, false, null, false, true, false)]
    [InlineData(null, null, true, null, false, true, true)]
    [InlineData(null, false, null, null, false, false, true)]
    [InlineData(null, false, false, null, false, false, false)]
    [InlineData(null, false, true, null, false, false, true)]
    [InlineData(null, true, null, null, false, true, true)]
    [InlineData(null, true, false, null, false, true, false)]
    [InlineData(null, true, true, null, false, true, true)]
    [InlineData(null, null, null, false, false, true, true)]
    [InlineData(null, null, false, false, false, true, false)]
    [InlineData(null, null, true, false, false, true, true)]
    [InlineData(null, false, null, false, false, false, true)]
    [InlineData(null, false, false, false, false, false, false)]
    [InlineData(null, false, true, false, false, false, true)]
    [InlineData(null, true, null, false, false, true, true)]
    [InlineData(null, true, false, false, false, true, false)]
    [InlineData(null, true, true, false, false, true, true)]
    [InlineData(null, null, null, true, true, false, false)]
    [InlineData(null, null, false, true, true, false, false)]
    [InlineData(null, false, null, true, true, false, false)]
    [InlineData(null, false, false, true, true, false, false)]
    [InlineData("Optimized", null, null, null, false, true, true)]
    [InlineData("Strict", null, null, null, false, false, false)]
    [InlineData("Shadow", null, null, null, true, false, false)]
    [InlineData(" sTrIcT ", null, null, null, false, false, false)]
    public void ReportingConfigurationResolvesExactProfile(string? mode, bool? published, bool? downtime,
        bool? shadow, bool expectedShadow, bool expectedPublished, bool expectedDowntime)
    {
        var configuration = CreateConfiguration("Server=unused;Database=unused;Integrated Security=True",
            published, downtime, shadow, mode).GetSection(SqlServerPersistenceOptions.SectionName);
        var options = new SqlServerPersistenceOptions();
        configuration.Bind(options);
        Assert.Equal(new SqlServerReportingConfiguration(expectedShadow, expectedPublished, expectedDowntime),
            options.GetReportingConfiguration(configuration));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Unknown")]
    [InlineData("1")]
    public void UnknownReportingModeFailsConfigurationResolution(string mode)
    {
        using var provider = CreateReportingProvider(
            "Server=unused;Database=unused;Integrated Security=True", null, null, null, mode);
        var error = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<IOperationalMetricReportingQueryProvider>());
        Assert.Contains("ReportingMode must be", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Optimized", true, null, null)]
    [InlineData("Strict", null, false, null)]
    [InlineData("Shadow", null, null, true)]
    [InlineData("Strict", null, null, false)]
    [InlineData("Optimized", false, null, null)]
    public void NamedAndLegacyReportingConfigurationCannotBeMixed(string mode, bool? published, bool? downtime, bool? shadow)
    {
        using var provider = CreateReportingProvider(
            "Server=unused;Database=unused;Integrated Security=True", published, downtime, shadow, mode);
        var error = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<IOperationalMetricReportingQueryProvider>());
        Assert.Contains("cannot be combined with legacy reporting switches", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ReportingMode")]
    [InlineData("ReportingPublishedCandidate")]
    [InlineData("ReportingStatusAwareDowntime")]
    [InlineData("ReportingShadowVerification")]
    public void NestedReportingSettingsAreRejected(string key)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"{key}:Enabled"] = "true" })
            .Build();
        var options = new SqlServerPersistenceOptions();
        Assert.Throws<InvalidOperationException>(() =>
        {
            configuration.Bind(options);
            options.GetReportingConfiguration(configuration);
        });
    }

    internal static ServiceProvider CreateReportingProvider(
        string connectionString, bool? published, bool? downtime, bool? shadow, string? mode = null)
    {
        var configuration = CreateConfiguration(connectionString, published, downtime, shadow, mode);
        var services = new ServiceCollection();
        services.AddSqlServerPersistenceProvider(configuration.GetSection(SqlServerPersistenceOptions.SectionName));
        services.AddFactoryConnectPersistence(configuration,
            PersistenceProviderCapabilities.OperationalMetricReportingQuery |
            PersistenceProviderCapabilities.OperationalMetricProjectionQuery |
            PersistenceProviderCapabilities.MachineShiftOccurrenceRoster);
        services.AddFactoryConnectOperationalMetricReporting();
        return services.BuildServiceProvider();
    }

    private static IConfigurationRoot CreateConfiguration(
        string connectionString, bool? published, bool? downtime, bool? shadow, string? mode)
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
        if (mode is not null)
            settings["PersistenceProviders:SqlServer:ReportingMode"] = mode;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }
}
