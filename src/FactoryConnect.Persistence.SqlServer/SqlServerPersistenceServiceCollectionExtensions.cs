using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FactoryConnect.Persistence.SqlServer;

public static class SqlServerPersistenceServiceCollectionExtensions
{
    public const string ProviderKey = "SqlServer";

    public static IServiceCollection AddSqlServerPersistenceProvider(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var configurationSnapshot = new Lazy<SqlServerPersistenceConfigurationSnapshot>(
            () => SqlServerPersistenceConfigurationSnapshot.Create(configuration),
            LazyThreadSafetyMode.ExecutionAndPublication);

        services.AddSingleton<IShiftCompletionOeeQualifier>(provider => new SqlServerShiftCompletionOeeQualifier(
            provider.GetService<PersistenceOptions>()?.Provider == PersistenceProviderKey.Normalize(ProviderKey)
                ? configurationSnapshot.Value.ConnectionString : null));

        // Historical production uses transactional roster, target and accepted
        // production evidence independently of OEE publication modes.
        services.AddSingleton<IHistoricalProductionEvidenceReader>(provider =>
        {
            if (provider.GetService<PersistenceOptions>()?.Provider !=
                PersistenceProviderKey.Normalize(ProviderKey))
            {
                throw new InvalidOperationException(
                    "Historical production reporting requires SQL Server persistence.");
            }

            return new SqlServerHistoricalProductionEvidenceReader(
                configurationSnapshot.Value.ConnectionString);
        });

        services.AddSingleton<HistoricalProductionReportingService>();

        services.AddSingleton<IHistoricalShiftDowntimeReader>(provider => new SqlServerHistoricalShiftDowntimeReader(
            configurationSnapshot.Value.ConnectionString, provider.GetRequiredService<AvailabilityLossEvidenceReader>()));

        // Scope status-aware evidence to downtime. Never replace shared reporting/correction readers.
        services.AddSingleton<DowntimeReportReader>(provider =>
        {
            var evidence = provider.GetRequiredService<IHistoricalShiftDowntimeReader>();
            if (provider.GetService<PersistenceOptions>()?.Provider != PersistenceProviderKey.Normalize(ProviderKey) ||
                !configurationSnapshot.Value.Reporting.StatusAwareDowntime)
                return new DowntimeReportReader(provider.GetRequiredService<IProductionDayShiftOperationalMetricReader>(), evidence);
            var snapshot = configurationSnapshot.Value;
            var reader = new OperationalMetricReportReader(provider.GetRequiredService<IOperationalMetricProjectionQueryReader>(),
                downtimeCandidates: new SqlServerDowntimePublishedCandidateReader(snapshot.ConnectionString));
            return new DowntimeReportReader(new ProductionDayShiftOperationalMetricReader(
                provider.GetRequiredService<IMachineShiftOccurrenceRosterStore>(), reader), evidence);
        });

        // Keep the shared roster and metric readers authoritative for all other consumers.
        services.TryAddSingleton<IProductionDayShiftOperationalMetricQueryReader>(provider =>
        {
            var shifts = provider.GetRequiredService<IProductionDayShiftOperationalMetricReader>();
            if (provider.GetService<PersistenceOptions>()?.Provider == PersistenceProviderKey.Normalize(ProviderKey) &&
                configurationSnapshot.Value.Reporting.PublishedCandidate)
            {
                var snapshot = configurationSnapshot.Value;
                shifts = new SqlServerPublishedShiftReportReader(shifts,
                    provider.GetRequiredService<IMachineShiftOccurrenceRosterStore>(),
                    provider.GetRequiredService<IOperationalMetricProjectionQueryReader>(), snapshot.ConnectionString);
            }
            return new ProductionDayShiftOperationalMetricQueryReader(shifts);
        });

        // Scope candidate claims to aggregate OEE; other reporting and correction readers stay authoritative.
        services.AddSingleton<ProductionLineOeeReader>(provider =>
        {
            var qualifier = provider.GetService<IShiftCompletionOeeQualifier>();
            if (provider.GetService<PersistenceOptions>()?.Provider != PersistenceProviderKey.Normalize(ProviderKey) ||
                !configurationSnapshot.Value.Reporting.PublishedCandidate)
                return new ProductionLineOeeReader(provider.GetRequiredService<IProductionDayShiftOperationalMetricReader>(),
                    provider.GetRequiredService<AggregateOeeEvidenceReader>(), qualifier);
            var snapshot = configurationSnapshot.Value;
            var published = new SqlServerAggregateOeePublishedEvidenceReader(snapshot.ConnectionString);
            var reader = new OperationalMetricReportReader(provider.GetRequiredService<IOperationalMetricProjectionQueryReader>(), published);
            return new ProductionLineOeeReader(
                new ProductionDayShiftOperationalMetricReader(provider.GetRequiredService<IMachineShiftOccurrenceRosterStore>(), reader),
                new AggregateOeeEvidenceReader(reader, published), qualifier);
        });

        // Scope candidate evidence to historical ratio reports, not shared correction readers.
        services.AddSingleton<QualityRejectionReportReader>(provider =>
        {
            if (provider.GetService<PersistenceOptions>()?.Provider != PersistenceProviderKey.Normalize(ProviderKey) ||
                !configurationSnapshot.Value.Reporting.PublishedCandidate)
                return new QualityRejectionReportReader(provider.GetRequiredService<IProductionDayShiftOperationalMetricReader>(),
                    provider.GetRequiredService<QualityRejectionEvidenceReader>());
            var snapshot = configurationSnapshot.Value;
            var published = new SqlServerAggregateOeePublishedEvidenceReader(snapshot.ConnectionString);
            var reader = new OperationalMetricReportReader(provider.GetRequiredService<IOperationalMetricProjectionQueryReader>(), published);
            return new QualityRejectionReportReader(
                new ProductionDayShiftOperationalMetricReader(provider.GetRequiredService<IMachineShiftOccurrenceRosterStore>(), reader),
                new QualityRejectionEvidenceReader(reader, published));
        });
        services.AddSingleton<AvailabilityLossReportReader>(provider =>
        {
            if (provider.GetService<PersistenceOptions>()?.Provider != PersistenceProviderKey.Normalize(ProviderKey) ||
                !configurationSnapshot.Value.Reporting.PublishedCandidate)
                return new AvailabilityLossReportReader(provider.GetRequiredService<IProductionDayShiftOperationalMetricReader>(),
                    provider.GetRequiredService<AvailabilityLossEvidenceReader>());
            var snapshot = configurationSnapshot.Value;
            var published = new SqlServerAggregateOeePublishedEvidenceReader(snapshot.ConnectionString);
            var reader = new OperationalMetricReportReader(provider.GetRequiredService<IOperationalMetricProjectionQueryReader>(), published);
            return new AvailabilityLossReportReader(
                new ProductionDayShiftOperationalMetricReader(provider.GetRequiredService<IMachineShiftOccurrenceRosterStore>(), reader),
                new AvailabilityLossEvidenceReader(reader, published));
        });

        return services.AddPersistenceProvider(
            new PersistenceProviderRegistration(
                ProviderKey,
                PersistenceProviderCapabilities.Core |
                PersistenceProviderCapabilities.MetricAggregationRevisionReading |
                PersistenceProviderCapabilities.RevisionedOperationalMetricSnapshotReading |
                PersistenceProviderCapabilities.OperationalMetricProjectionStorage |
                PersistenceProviderCapabilities.OperationalMetricCoverageAssessmentStorage |
                PersistenceProviderCapabilities.OperationalMetricProjectionQuery |
                PersistenceProviderCapabilities.OperationalMetricReportingQuery |
                PersistenceProviderCapabilities.MachineShiftOccurrenceRoster |
                PersistenceProviderCapabilities.CurrentStateAuthorityReading,
                _ =>
                {
                    var snapshot = configurationSnapshot.Value;
                    var connectionString = snapshot.ConnectionString;
                    var observationStore =
                        new SqlServerObservationIngestionStore(connectionString);
                    var currentStateRequested = services.Any(
                        static descriptor =>
                            descriptor.ServiceType ==
                            typeof(ICurrentStateAuthorityCutProvider));
                    var mappingStore = currentStateRequested
                        ? new SqlServerMappingCoverageAuthorityStore(connectionString)
                        : null;
                    var stateActivityStore = currentStateRequested
                        ? new SqlServerMachineStateActivityAuthorityStore(connectionString)
                        : null;
                    var productionContextActivityReader = currentStateRequested
                        ? new SqlServerProductionContextActivityReader(
                            connectionString,
                            new ObservationProcessorId("machine-state-activity"))
                        : null;
                    var authorityCutProvider = currentStateRequested
                        ? new SqlServerCurrentStateAuthorityCutProvider(connectionString)
                        : null;

                    var metricAggregationStore =
                        new SqlServerMetricAggregationStore(connectionString);

                    return new PersistenceProviderServices(
                        observationStore,
                        new SqlServerProductionContextProcessingStore(connectionString),
                        new SqlServerMetricInputStore(connectionString),
                        metricAggregationStore,
                        metricAggregationRevisionReader: metricAggregationStore,
                        revisionedOperationalMetricComponentSnapshotReader: metricAggregationStore,
                        operationalMetricProjectionStore:
                            new SqlServerOperationalMetricProjectionStore(connectionString),
                        operationalMetricProjectionQueryReader:
                            new SqlServerOperationalMetricProjectionQueryReader(connectionString),
                        operationalMetricReportingQueryProvider:
                            new SqlServerOperationalMetricReportingQueryProvider(connectionString, snapshot.Reporting.ShadowVerification, snapshot.Reporting.PublishedCandidate),
                        machineShiftOccurrenceRosterStore:
                            new SqlServerMachineShiftOccurrenceRosterStore(connectionString),
                        currentStateAuthorityCutProvider: authorityCutProvider,
                        mappingCoverageAuthorityStore: mappingStore,
                        machineStateActivityAuthorityStore: stateActivityStore,
                        productionContextActivityReader:
                            productionContextActivityReader,
                        operationalMetricProjectionPrerequisite:
                            new SqlServerOperationalMetricProjectionPrerequisite(connectionString),
                        operationalMetricCoverageAssessmentStore:
                            new SqlServerOperationalMetricCoverageAssessmentStore(connectionString),
                        operationalMetricContainmentPublisher:
                            new SqlServerOperationalMetricContainmentPublisher(connectionString));
                },
                _ =>
                {
                    var snapshot = configurationSnapshot.Value;

                    return new SqlServerPersistenceStartupGate(
                        snapshot.ConnectionString,
                        snapshot.StartupOptions);
                }));
    }

    private sealed record SqlServerPersistenceConfigurationSnapshot(
        string ConnectionString,
        SqlPersistenceStartupOptions StartupOptions,
        SqlServerReportingConfiguration Reporting)
    {
        public static SqlServerPersistenceConfigurationSnapshot Create(
            IConfiguration configuration)
        {
            var options = new SqlServerPersistenceOptions();
            configuration.Bind(options);

            return new SqlServerPersistenceConfigurationSnapshot(
                options.GetRequiredConnectionString(),
                options.GetStartupOptions(),
                options.GetReportingConfiguration(configuration));
        }
    }
}
