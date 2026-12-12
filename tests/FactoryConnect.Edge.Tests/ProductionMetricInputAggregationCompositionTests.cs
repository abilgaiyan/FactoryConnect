using FactoryConnect.Abstractions;
using FactoryConnect.Core;
using FactoryConnect.Core.Machines;
using FactoryConnect.Edge;
using FactoryConnect.Infrastructure;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FactoryConnect.Edge.Tests;

public sealed class ProductionMetricInputAggregationCompositionTests
{
    [Fact]
    public async Task ActivityAndQuantityProducersFeedOneAggregateStreamAndResume()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var activityStreamId = new ObservationStreamId(machineId, "activity");
        var quantityStreamId = new ObservationStreamId(
            machineId,
            "production-quantity");
        var configuration = CreateConfiguration();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFactoryConnectEdgePersistence(configuration);
        services.AddFactoryConnectObservationProcessing(
            configuration,
            activityStreamId);
        services.AddFactoryConnectProductionMetricInputs(
            configuration,
            activityStreamId);
        services.AddFactoryConnectMetricAggregation(
            configuration,
            [machineId]);

        await using var provider = services.BuildServiceProvider();
        var authorityStore = provider.GetRequiredService<
            InMemoryMachineStateActivityAuthorityStore>();
        await SeedActivityAsync(authorityStore, activityStreamId);

        var quantityReader = provider.GetRequiredService<
            InMemoryProductionQuantityEvidenceReader>();
        quantityReader.Add(
            new DurableProductionQuantityEvidence(
                new ObservationPosition(1),
                quantityStreamId,
                new ProductionQuantityEvidence
                {
                    Id = new ProductionQuantityEvidenceId("Q-1"),
                    CompanyId = new CompanyId("COMP-1"),
                    SiteId = new SiteId("SITE-1"),
                    ProductionLineId = new ProductionLineId("LINE-1"),
                    MachineId = machineId,
                    ShiftId = new ShiftId("SHIFT-1"),
                    ProductionContextAssignmentId =
                        new ProductionContextAssignmentId("CTX-1"),
                    OccurredAtUtc = new DateTimeOffset(
                        2026,
                        8,
                        27,
                        10,
                        30,
                        0,
                        TimeSpan.Zero),
                    GoodQuantity = 3,
                }));

        var producers = provider.GetRequiredService<
            ProductionMetricInputRuntimeSet>();
        Assert.Equal(
            1,
            await producers.ActivityRuntimes[0].RunCycleAsync(
                CancellationToken.None));
        Assert.Equal(
            1,
            await producers.QuantityRuntimes[0].RunCycleAsync(
                CancellationToken.None));

        var inputReader = provider.GetRequiredService<IMetricInputReader>();
        var metricStreamId = MetricInputStreamId.ForMachine(machineId);
        var inputBatch = await inputReader.ReadAsync(
            new MetricInputReadRequest(
                metricStreamId,
                afterPosition: null,
                maxCount: 100),
            CancellationToken.None);

        Assert.NotEmpty(inputBatch.Facts);
        Assert.Contains(
            inputBatch.Facts,
            static fact => fact.Fact.Key == "duration.running");
        Assert.Contains(
            inputBatch.Facts,
            static fact => fact.Fact.Key == "quantity.good");
        Assert.Equal(
            Enumerable.Range(1, inputBatch.Facts.Count)
                .Select(static value => new MetricInputPosition((ulong)value)),
            inputBatch.Facts.Select(static fact => fact.Position));

        var aggregationSet = provider.GetRequiredService<
            MetricAggregationProcessingRuntimeSet>();
        Assert.True(await aggregationSet.RunCycleAsync(CancellationToken.None));

        var aggregationStore = provider.GetRequiredService<IMetricAggregationStore>();
        var aggregationRuntime = Assert.Single(aggregationSet.Runtimes);
        var aggregationCheckpoint = await aggregationStore.ReadCheckpointAsync(
            aggregationRuntime.ProcessorId,
            metricStreamId,
            CancellationToken.None);
        Assert.NotNull(aggregationCheckpoint);
        Assert.Equal(inputBatch.ThroughPosition, aggregationCheckpoint.Position);

        foreach (var positioned in inputBatch.Facts)
        {
            var aggregate = await aggregationStore.ReadShiftAggregateAsync(
                aggregationRuntime.ProcessorId,
                new ShiftMetricAggregateKey(
                    machineId,
                    positioned.ShiftOccurrenceId,
                    positioned.Fact.Key),
                CancellationToken.None);
            Assert.NotNull(aggregate);
        }

        var restartedActivity = new ProductionContextProcessingRuntime(
            producers.ActivityRuntimes[0].ProcessorId,
            provider.GetRequiredService<IProductionContextActivityReader>(),
            provider.GetRequiredService<IProductionContextReader>(),
            provider.GetRequiredService<ShiftOccurrenceResolver>(),
            provider.GetRequiredService<PlannedProductionIntervalResolver>(),
            provider.GetRequiredService<IProductionContextProcessingStore>(),
            provider.GetRequiredService<ProductionContextProcessingScope>(),
            batchSize: 100);
        var restartedQuantity = new ProductionQuantityFactProcessingRuntime(
            producers.QuantityRuntimes[0].ProcessorId,
            provider.GetRequiredService<IProductionQuantityEvidenceReader>(),
            provider.GetRequiredService<ShiftOccurrenceResolver>(),
            provider.GetRequiredService<IProductionContextProcessingStore>(),
            quantityStreamId,
            batchSize: 100);
        var restartedAggregation = new MetricAggregationProcessingRuntime(
            aggregationRuntime.ProcessorId,
            inputReader,
            aggregationStore,
            metricStreamId,
            batchSize: 100);

        Assert.Equal(
            0,
            await restartedActivity.RunCycleAsync(CancellationToken.None));
        Assert.Equal(
            0,
            await restartedQuantity.RunCycleAsync(CancellationToken.None));
        Assert.Equal(
            0,
            await restartedAggregation.RunCycleAsync(CancellationToken.None));

        var afterRestart = await inputReader.ReadAsync(
            new MetricInputReadRequest(
                metricStreamId,
                afterPosition: null,
                maxCount: 100),
            CancellationToken.None);
        Assert.Equal(inputBatch.Facts, afterRestart.Facts);
    }

    [Fact]
    public async Task SqlSupervisorMasterSelectsExistingReaderWithoutLegacySwitch()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var activity = new ObservationStreamId(machineId, "activity");
        var configuration = CreateConfiguration();
        configuration["ProductionProcessing:QuantityStreamKey"] = null;
        configuration["SupervisorAuthoritativeProduction:ReadConnectionString"] =
            "Server=localhost;Database=Unused;Integrated Security=true;TrustServerCertificate=true";
        var master = new ProductionQuantityMasterPayload(1, machineId.Value,
            ProductionQuantitySource.Supervisor, ProductionQuantityMasterPayload.SupervisorStreamKey);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFactoryConnectEdgePersistence(configuration);
        services.AddFactoryConnectObservationProcessing(configuration, activity);
        services.AddFactoryConnectProductionMetricInputs(configuration, [activity], quantityMasters: [master]);
        await using var provider = services.BuildServiceProvider();
        Assert.IsType<SupervisorPublicationQuantityEvidenceReader>(
            provider.GetRequiredService<IProductionQuantityEvidenceReader>());
        var runtime = Assert.Single(provider.GetRequiredService<ProductionMetricInputRuntimeSet>().QuantityRuntimes);
        Assert.StartsWith("supervisor-production-quantity:", runtime.ProcessorId.Value);
    }

    [Fact]
    public void SqlQuantityAuthorityRejectsMissingForeignDuplicateAndUnqualifiedCncMasters()
    {
        var machineId = new MachineId(Guid.NewGuid());
        var activity = new ObservationStreamId(machineId, "activity");
        var master = new ProductionQuantityMasterPayload(1, machineId.Value,
            ProductionQuantitySource.Supervisor, ProductionQuantityMasterPayload.SupervisorStreamKey);
        void Register(ProductionQuantityMasterPayload[] masters)
        {
            var configuration = CreateConfiguration();
            var services = new ServiceCollection();
            services.AddFactoryConnectProductionMetricInputs(configuration, [activity], quantityMasters: masters);
        }
        Assert.Throws<InvalidOperationException>(() => Register([]));
        Assert.Throws<InvalidOperationException>(() => Register([master with { MachineId = Guid.NewGuid() }]));
        Assert.Throws<ArgumentException>(() => Register([master, master]));
        Assert.Throws<InvalidOperationException>(() => Register([master with
        {
            Source = ProductionQuantitySource.CncCounter, StreamKey = "production-quantity"
        }]));
        Assert.Throws<InvalidOperationException>(() => Register([master]));
    }

    [Fact]
    public async Task MixedSqlQuantityMastersPreservePerMachineProcessorIdentity()
    {
        var cnc = new MachineId(Guid.NewGuid());
        var supervisor = new MachineId(Guid.NewGuid());
        ObservationStreamId[] streams = [new(cnc, "mtconnect:CNC"), new(supervisor, "mtconnect:SUP")];
        var configuration = CreateConfiguration();
        var machineSettings = configuration.GetSection("ProductionProcessing").AsEnumerable()
            .Where(pair => pair.Key.StartsWith("ProductionProcessing:Contexts:", StringComparison.Ordinal) ||
                pair.Key.StartsWith("ProductionProcessing:PlannedProduction:", StringComparison.Ordinal) ||
                pair.Key is "ProductionProcessing:CompanyId" or "ProductionProcessing:SiteId" or "ProductionProcessing:ProductionLineId")
            .Where(pair => pair.Value is not null).ToArray();
        for (var index = 0; index < streams.Length; index++)
        {
            var prefix = $"ProductionProcessing:Machines:{index}:";
            foreach (var pair in machineSettings)
                configuration[prefix + pair.Key["ProductionProcessing:".Length..]] = pair.Value;
            configuration[prefix + "MachineId"] = streams[index].MachineId.Value.ToString("D");
            configuration[prefix + "ActivityStreamKey"] = streams[index].StreamKey;
            configuration[$"ObservationProcessing:Streams:{index}:MachineId"] = streams[index].MachineId.Value.ToString("D");
            configuration[$"ObservationProcessing:Streams:{index}:StreamKey"] = streams[index].StreamKey;
            configuration[prefix + "Contexts:0:AssignmentId"] = $"CTX-{index}";
        }
        const string connection = "Server=localhost;Database=Unused;Integrated Security=true;TrustServerCertificate=true";
        configuration["PersistenceProviders:SqlServer:ConnectionString"] = connection;
        configuration["SupervisorAuthoritativeProduction:ReadConnectionString"] = connection;
        ProductionQuantityMasterPayload[] masters =
        [
            new(1, cnc.Value, ProductionQuantitySource.CncCounter, "production-quantity"),
            new(1, supervisor.Value, ProductionQuantitySource.Supervisor, ProductionQuantityMasterPayload.SupervisorStreamKey)
        ];
        CncQuantityCounterBinding binding = new(cnc.Value, streams[0].StreamKey, "mtconnect", "count", "part_count");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFactoryConnectEdgePersistence(configuration);
        services.AddFactoryConnectObservationProcessing(configuration, streams);
        services.AddFactoryConnectProductionMetricInputs(configuration, streams, quantityMasters: masters, cncBindings: [binding]);
        await using var provider = services.BuildServiceProvider();
        var runtimes = provider.GetRequiredService<ProductionMetricInputRuntimeSet>();
        Assert.Equal(2, runtimes.QuantityRuntimes.Count);
        Assert.Equal($"production-quantity:{cnc}", runtimes.QuantityRuntimes[0].ProcessorId.Value);
        Assert.Equal($"supervisor-production-quantity:{supervisor}", runtimes.QuantityRuntimes[1].ProcessorId.Value);

        Assert.Throws<InvalidOperationException>(() => new ServiceCollection()
            .AddFactoryConnectProductionMetricInputs(configuration, streams, quantityMasters: masters));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection()
            .AddFactoryConnectProductionMetricInputs(configuration, streams, quantityMasters: masters,
                cncBindings: [binding with { AcquisitionStreamKey = "foreign" }]));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection()
            .AddFactoryConnectProductionMetricInputs(configuration, streams, quantityMasters: masters,
                cncBindings: [binding, binding with { MachineId = supervisor.Value }]));
    }

    private static async Task SeedActivityAsync(
        InMemoryMachineStateActivityAuthorityStore store,
        ObservationStreamId streamId)
    {
        var processorId = new ObservationProcessorId("machine-state-activity");
        var position = new ObservationPosition(1);
        var period = new DurableMachineActivityPeriod(
            processorId,
            position,
            streamId,
            instanceId: 1,
            sequence: 1,
            new MachineActivityPeriod(
                streamId.MachineId,
                MachineState.Running,
                new DateTimeOffset(2026, 8, 27, 10, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 8, 27, 11, 0, 0, TimeSpan.Zero)));
        var projection = new MachineStateActivityProjection(
            processorId,
            streamId,
            position,
            [],
            MachineState.Running,
            null,
            null);
        var proposal = new MachineStateActivityAuthorityPublication(
            null,
            null,
            projection,
            [],
            [period],
            new EvaluationAuthorityReplayIdentity(
                processorId,
                streamId,
                position,
                MachineState.Running,
                1,
                CanonicalCurrentStateContinuityPolicies.Preserve.Reference));

        Assert.IsType<MachineStateActivityAuthorityPublicationAccepted>(
            await store.PublishAsync(proposal, CancellationToken.None));
    }

    private static IConfiguration CreateConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "InMemory",
                    ["ObservationProcessing:BatchSize"] = "100",
                    ["ObservationProcessing:PollingInterval"] = "00:00:01",
                    ["ProductionProcessing:BatchSize"] = "100",
                    ["ProductionProcessing:PollingInterval"] = "00:00:01",
                    ["ProductionProcessing:CompanyId"] = "COMP-1",
                    ["ProductionProcessing:SiteId"] = "SITE-1",
                    ["ProductionProcessing:ProductionLineId"] = "LINE-1",
                    ["ProductionProcessing:Contexts:0:AssignmentId"] = "CTX-1",
                    ["ProductionProcessing:Contexts:0:EffectiveFrom"] =
                        "2026-01-01T00:00:00+00:00",
                    ["ProductionProcessing:QuantityStreamKey"] =
                        "production-quantity",
                    ["ProductionProcessing:ShiftSchedules:0:AssignmentId"] =
                        "SHIFT-SCHEDULE-1",
                    ["ProductionProcessing:ShiftSchedules:0:CompanyId"] = "COMP-1",
                    ["ProductionProcessing:ShiftSchedules:0:SiteId"] = "SITE-1",
                    ["ProductionProcessing:ShiftSchedules:0:ProductionLineId"] = "LINE-1",
                    ["ProductionProcessing:ShiftSchedules:0:ShiftId"] = "SHIFT-1",
                    ["ProductionProcessing:ShiftSchedules:0:Name"] = "Shift 1",
                    ["ProductionProcessing:ShiftSchedules:0:TimeZoneId"] = "UTC",
                    ["ProductionProcessing:ShiftSchedules:0:StartsAtLocal"] = "06:00:00",
                    ["ProductionProcessing:ShiftSchedules:0:EndsAtLocal"] = "14:00:00",
                    ["ProductionProcessing:ShiftSchedules:0:ActiveDays:0"] = "Monday",
                    ["ProductionProcessing:ShiftSchedules:0:ActiveDays:1"] = "Tuesday",
                    ["ProductionProcessing:ShiftSchedules:0:ActiveDays:2"] = "Wednesday",
                    ["ProductionProcessing:ShiftSchedules:0:ActiveDays:3"] = "Thursday",
                    ["ProductionProcessing:ShiftSchedules:0:ActiveDays:4"] = "Friday",
                    ["ProductionProcessing:ShiftSchedules:0:ActiveDays:5"] = "Saturday",
                    ["ProductionProcessing:ShiftSchedules:0:ActiveDays:6"] = "Sunday",
                    ["ProductionProcessing:ShiftSchedules:0:EffectiveFrom"] = "2026-01-01",
                    ["ProductionProcessing:PlannedProduction:AssignmentId"] =
                        "POT-1",
                    ["ProductionProcessing:PlannedProduction:TimeZoneId"] = "UTC",
                    ["ProductionProcessing:PlannedProduction:StartsAtLocal"] =
                        "06:00:00",
                    ["ProductionProcessing:PlannedProduction:EndsAtLocal"] =
                        "14:00:00",
                    ["ProductionProcessing:PlannedProduction:EffectiveFrom"] =
                        "2026-01-01",
                    ["MetricAggregation:BatchSize"] = "100",
                    ["MetricAggregation:PollingInterval"] = "00:00:01",
                })
            .Build();
}
