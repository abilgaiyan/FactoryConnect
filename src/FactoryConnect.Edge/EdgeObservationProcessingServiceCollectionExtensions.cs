using System.Globalization;
using FactoryConnect.Abstractions;
using FactoryConnect.Core;
using FactoryConnect.Core.Machines;
using FactoryConnect.Infrastructure;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FactoryConnect.Edge;

public static class EdgeObservationProcessingServiceCollectionExtensions
{
    public const string SectionName = "ObservationProcessing";

    private static readonly ObservationProcessorId StateActivityProcessorId =
        new("machine-state-activity");

    public static IServiceCollection AddFactoryConnectObservationProcessing(
        this IServiceCollection services,
        IConfiguration configuration,
        ObservationStreamId streamId) =>
        services.AddFactoryConnectObservationProcessing(
            configuration,
            [streamId]);

    public static IServiceCollection AddFactoryConnectObservationProcessing(
        this IServiceCollection services,
        IConfiguration configuration,
        IReadOnlyList<ObservationStreamId> streamIds,
        IReadOnlyList<MachineSignalMasterPayload>? signalMasters = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(streamIds);

        if (streamIds.Count == 0)
        {
            throw new ArgumentException(
                "At least one observation stream is required.",
                nameof(streamIds));
        }

        if (streamIds.Distinct().Count() != streamIds.Count)
        {
            throw new ArgumentException(
                "Observation processing streams must be unique.",
                nameof(streamIds));
        }

        var streams = streamIds.ToArray();
        var section = configuration.GetRequiredSection(SectionName);
        var batchSize = int.Parse(
            section["BatchSize"] ??
                throw new InvalidOperationException(
                    "ObservationProcessing:BatchSize is required."),
            CultureInfo.InvariantCulture);
        var pollingInterval = TimeSpan.Parse(
            section["PollingInterval"] ??
                throw new InvalidOperationException(
                    "ObservationProcessing:PollingInterval is required."),
            CultureInfo.InvariantCulture);
        var options = new ObservationProcessingRuntimeOptions(
            batchSize,
            pollingInterval);
        Dictionary<ObservationStreamId, MachineSignalMappingConfiguration> mappings;
        Dictionary<ObservationStreamId, (string Source, string Address)> executionNormalizations;
        Dictionary<ObservationStreamId, (string Source, string Address)> moxaNormalizations;
        if (signalMasters is null)
        {
            mappings = ReadMappingConfigurations(section, streams);
            executionNormalizations = ReadExecutionNormalizations(section, mappings);
            moxaNormalizations = ReadMoxaStatusNormalizations(section, mappings);
        }
        else
        {
            mappings = [];
            executionNormalizations = [];
            moxaNormalizations = [];
            foreach (var master in signalMasters)
            {
                var stream = streams.SingleOrDefault(candidate =>
                    candidate.MachineId.Value == master.MachineId &&
                    string.Equals(candidate.StreamKey, master.StreamKey, StringComparison.Ordinal));
                if (stream is null || !mappings.TryAdd(stream, master.ToDomain()))
                    throw new InvalidOperationException("SQL signal master has a foreign or duplicate stream.");
                if (master.ExecutionNormalization is { } execution)
                    executionNormalizations.Add(stream, (execution.Source, execution.Address));
                if (master.MoxaStatusNormalization is { } moxa)
                    moxaNormalizations.Add(stream, (moxa.Source, moxa.Address));
            }
            if (mappings.Count != streams.Length)
                throw new InvalidOperationException("SQL signal masters must cover every registered observation stream.");
        }
        var demoCanonicalInputs = bool.TryParse(
            configuration["DemoCanonicalInputs:Enabled"], out var demoEnabled) && demoEnabled;
        if (demoCanonicalInputs && (executionNormalizations.Count != 0 || moxaNormalizations.Count != 0))
        {
            throw new InvalidOperationException("Production execution normalization cannot be combined with demo canonical inputs.");
        }
        if (demoCanonicalInputs && mappings.Values.Any(mapping =>
            mapping.Mappings.Count != 1 ||
            !string.Equals(mapping.Mappings.Single().Source, "mtconnect", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(mapping.Mappings.Single().Address, "exec", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(mapping.Mappings.Single().SignalKey, CanonicalSignalKeys.Running, StringComparison.Ordinal) ||
            mapping.Mappings.Single().Type != SignalType.Digital))
        {
            throw new InvalidOperationException("Demo canonical inputs require exactly one exec to state.running Digital mapping per stream.");
        }

        services.AddSingleton(options);
        services.AddSingleton<SqlObservationReadRetryPolicy>();
        services.AddSingleton<InMemoryMappedMachineObservationSink>();
        services.AddSingleton<IMappedMachineObservationSink>(
            static provider =>
                provider.GetRequiredService<
                    InMemoryMappedMachineObservationSink>());
        services.AddSingleton<IDurableMappedObservationReader>(
            static provider =>
                provider.GetRequiredService<
                    InMemoryMappedMachineObservationSink>());

        services.RemoveAll<InMemoryMappingCoverageAuthorityStore>();
        services.RemoveAll<IMappingCoverageAuthorityStore>();
        services.RemoveAll<InMemoryMachineStateActivityAuthorityStore>();
        services.RemoveAll<IMachineStateActivityAuthorityStore>();
        services.RemoveAll<IMachineStateActivityCursorReader>();
        services.RemoveAll<CurrentStateContinuityPolicy>();
        services.RemoveAll<JointAuthorityMachineStateActivityProcessor>();
        services.RemoveAll<IMappedMachineObservationProcessor>();

        services.AddSingleton<ObservationAuthorityStoreGraph>();
        services.AddSingleton<IMappingCoverageAuthorityStore>(
            static provider =>
                provider.GetRequiredService<ObservationAuthorityStoreGraph>()
                    .MappingStore);
        services.AddSingleton<IMachineStateActivityAuthorityStore>(
            static provider =>
                provider.GetRequiredService<ObservationAuthorityStoreGraph>()
                    .StateActivityStore);
        services.AddSingleton<InMemoryMappingCoverageAuthorityStore>(
            static provider =>
                RequireConcreteCompatibility<
                    InMemoryMappingCoverageAuthorityStore>(
                    provider.GetRequiredService<ObservationAuthorityStoreGraph>()
                        .MappingStore));
        services.AddSingleton<InMemoryMachineStateActivityAuthorityStore>(
            static provider =>
                RequireConcreteCompatibility<
                    InMemoryMachineStateActivityAuthorityStore>(
                    provider.GetRequiredService<ObservationAuthorityStoreGraph>()
                        .StateActivityStore));
        services.AddSingleton<IMachineStateActivityCursorReader>(
            static provider => new JointMachineStateActivityCursorReader(
                provider.GetRequiredService<ObservationAuthorityStoreGraph>()
                    .StateActivityStore));
        services.AddSingleton(
            CanonicalCurrentStateContinuityPolicies.Preserve);
        services.AddSingleton<JointAuthorityMachineStateActivityProcessor>(
            static provider => new JointAuthorityMachineStateActivityProcessor(
                StateActivityProcessorId,
                provider.GetRequiredService<ObservationAuthorityStoreGraph>()
                    .StateActivityStore,
                provider.GetRequiredService<
                    CurrentStateContinuityPolicy>()));
        services.AddSingleton<IMappedMachineObservationProcessor>(
            static provider => provider.GetRequiredService<
                JointAuthorityMachineStateActivityProcessor>());

        services.AddSingleton<IDurableObservationReader>(
            static provider =>
                RequireCapability<IDurableObservationReader>(provider));
        services.AddSingleton<IObservationProcessingCheckpointStore>(
            static provider =>
                RequireCapability<
                    IObservationProcessingCheckpointStore>(provider));

        services.AddSingleton(
            provider =>
            {
                var rawReader = provider.GetRequiredService<
                    IDurableObservationReader>();
                var checkpoints = provider.GetRequiredService<
                    IObservationProcessingCheckpointStore>();
                var mappedSink = provider.GetRequiredService<
                    IMappedMachineObservationSink>();
                var authorityGraph = provider.GetRequiredService<
                    ObservationAuthorityStoreGraph>();
                var mappedReader = provider.GetRequiredService<
                    IDurableMappedObservationReader>();
                var cursorReader = provider.GetRequiredService<
                    IMachineStateActivityCursorReader>();
                var stateActivityProcessor = provider.GetRequiredService<
                    IMappedMachineObservationProcessor>();
                List<DurableObservationProcessingPipeline> pipelines = [];

                foreach (var streamId in streams)
                {
                    IObservationProcessor mappingProcessor = new MachineSignalMappingProcessor(
                        new ObservationProcessorId("canonical-mapping"),
                        mappings[streamId],
                        mappedSink,
                        authorityGraph.MappingStore);
                    if (executionNormalizations.TryGetValue(streamId, out var execution))
                    {
                        mappingProcessor = new ExecutionNormalizationProcessor(
                            mappingProcessor, streamId, execution.Source, execution.Address);
                    }
                    if (moxaNormalizations.TryGetValue(streamId, out var moxa))
                    {
                        mappingProcessor = new MoxaStatusNormalizationProcessor(
                            mappingProcessor, streamId, moxa.Source, moxa.Address);
                    }
                    if (demoCanonicalInputs)
                    {
                        mappingProcessor = new DemoExecutionMappingProcessor(mappingProcessor);
                    }

                    pipelines.Add(
                        new DurableObservationProcessingPipeline(
                            new ObservationProcessingRuntime(
                                rawReader,
                                checkpoints,
                                mappingProcessor,
                                streamId,
                                options,
                                provider.GetRequiredService<SqlObservationReadRetryPolicy>()),
                            new MappedObservationProcessingRuntime(
                                mappedReader,
                                cursorReader,
                                stateActivityProcessor,
                                streamId,
                                options,
                                provider.GetRequiredService<SqlObservationReadRetryPolicy>()),
                            pollingInterval));
                }

                return new DurableObservationProcessingPipelineSet(
                    pipelines,
                    pollingInterval);
            });

        if (streams.Length == 1)
        {
            services.AddSingleton(
                static provider =>
                    provider.GetRequiredService<
                        DurableObservationProcessingPipelineSet>()
                        .Pipelines[0]);
        }

        services.AddHostedService<DurableObservationProcessingWorker>();

        return services;
    }

    private static TCapability RequireCapability<TCapability>(
        IServiceProvider provider)
        where TCapability : class
    {
        var store = provider.GetRequiredService<
            IObservationIngestionStore>();

        return store as TCapability ??
            throw new InvalidOperationException(
                $"The selected persistence provider does not support " +
                $"required processing capability '{typeof(TCapability).Name}'.");
    }

    private static TConcrete RequireConcreteCompatibility<TConcrete>(
        object selected)
        where TConcrete : class =>
        selected as TConcrete ??
        throw new InvalidOperationException(
            "The selected observation authority store cannot be exposed " +
            $"through concrete compatibility service '{typeof(TConcrete).Name}'.");

    private static Dictionary<
        ObservationStreamId,
        MachineSignalMappingConfiguration> ReadMappingConfigurations(
        IConfigurationSection section,
        ObservationStreamId[] streamIds)
    {
        var streamSections = section.GetSection("Streams").GetChildren().ToArray();

        if (streamSections.Length == 0)
        {
            if (streamIds.Length != 1)
            {
                throw new InvalidOperationException(
                    "ObservationProcessing:Streams is required when multiple " +
                    "observation streams are configured.");
            }

            var streamId = streamIds[0];
            return new Dictionary<
                ObservationStreamId,
                MachineSignalMappingConfiguration>
            {
                [streamId] = new MachineSignalMappingConfiguration
                {
                    MachineId = streamId.MachineId,
                    Mappings = ReadMappings(section.GetSection("Mappings")),
                },
            };
        }

        Dictionary<
            ObservationStreamId,
            MachineSignalMappingConfiguration> configured = [];

        foreach (var streamSection in streamSections)
        {
            var machineId = new MachineId(
                Guid.Parse(Required(streamSection, "MachineId")));
            var streamKey = Required(streamSection, "StreamKey");
            var registeredStream = streamIds.FirstOrDefault(
                stream =>
                    stream.MachineId == machineId &&
                    string.Equals(
                        stream.StreamKey,
                        streamKey,
                        StringComparison.Ordinal));

            if (registeredStream is null)
            {
                throw new InvalidOperationException(
                    "ObservationProcessing:Streams contains a stream that is not " +
                    "registered for processing.");
            }

            if (!configured.TryAdd(
                    registeredStream,
                    new MachineSignalMappingConfiguration
                    {
                        MachineId = machineId,
                        Mappings = ReadMappings(
                            streamSection.GetSection("Mappings")),
                    }))
            {
                throw new InvalidOperationException(
                    $"Duplicate observation processing stream '{streamKey}'.");
            }
        }

        foreach (var streamId in streamIds)
        {
            if (!configured.ContainsKey(streamId))
            {
                throw new InvalidOperationException(
                    $"No observation processing mapping configuration exists " +
                    $"for machine '{streamId.MachineId}' and stream " +
                    $"'{streamId.StreamKey}'.");
            }
        }

        return configured;
    }

    private static Dictionary<ObservationStreamId, (string Source, string Address)> ReadExecutionNormalizations(
        IConfigurationSection section,
        IReadOnlyDictionary<ObservationStreamId, MachineSignalMappingConfiguration> mappings)
    {
        var streamSections = section.GetSection("Streams").GetChildren().ToArray();
        if (streamSections.Length > 0 && section.GetSection("ExecutionNormalization").Exists())
        {
            throw new InvalidOperationException("Configure execution normalization per stream when Streams is present.");
        }

        Dictionary<ObservationStreamId, (string Source, string Address)> result = [];
        foreach (var (streamId, mappingConfiguration) in mappings)
        {
            var owner = streamSections.Length == 0
                ? section
                : streamSections.Single(stream =>
                    Guid.Parse(Required(stream, "MachineId")) == streamId.MachineId.Value &&
                    string.Equals(Required(stream, "StreamKey"), streamId.StreamKey, StringComparison.Ordinal));
            var normalization = owner.GetSection("ExecutionNormalization");
            if (!normalization.Exists())
            {
                continue;
            }

            var source = Required(normalization, "Source");
            var address = Required(normalization, "Address");
            ArgumentException.ThrowIfNullOrWhiteSpace(source);
            ArgumentException.ThrowIfNullOrWhiteSpace(address);
            var matches = mappingConfiguration.Mappings.Where(mapping =>
                string.Equals(mapping.Source, source, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(mapping.Address, address, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1 || matches[0].Type != SignalType.Digital ||
                !string.Equals(matches[0].SignalKey, CanonicalSignalKeys.Running, StringComparison.Ordinal) ||
                matches[0].Invert)
            {
                throw new InvalidOperationException(
                    "Execution normalization requires exactly one matching, non-inverted Digital state.running mapping.");
            }

            result.Add(streamId, (source, address));
        }

        return result;
    }

    private static Dictionary<ObservationStreamId, (string Source, string Address)> ReadMoxaStatusNormalizations(
        IConfigurationSection section,
        IReadOnlyDictionary<ObservationStreamId, MachineSignalMappingConfiguration> mappings)
    {
        var streamSections = section.GetSection("Streams").GetChildren().ToArray();
        if (streamSections.Length > 0 && section.GetSection("MoxaStatusNormalization").Exists())
        {
            throw new InvalidOperationException("Configure MOXA status normalization per stream when Streams is present.");
        }

        Dictionary<ObservationStreamId, (string Source, string Address)> result = [];
        foreach (var (streamId, configuration) in mappings)
        {
            var owner = streamSections.Length == 0 ? section : streamSections.Single(stream =>
                Guid.Parse(Required(stream, "MachineId")) == streamId.MachineId.Value &&
                string.Equals(Required(stream, "StreamKey"), streamId.StreamKey, StringComparison.Ordinal));
            var normalization = owner.GetSection("MoxaStatusNormalization");
            var statusMappings = configuration.Mappings.Where(mapping => string.Equals(
                mapping.SignalKey, CanonicalSignalKeys.OperationalState, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (!normalization.Exists())
            {
                if (statusMappings.Length != 0)
                {
                    throw new InvalidOperationException("state.operational requires explicit MOXA status normalization.");
                }
                continue;
            }

            if (owner.GetSection("ExecutionNormalization").Exists())
            {
                throw new InvalidOperationException("MOXA and execution normalization cannot own the same stream.");
            }
            var source = Required(normalization, "Source");
            var address = Required(normalization, "Address");
            ArgumentException.ThrowIfNullOrWhiteSpace(source);
            ArgumentException.ThrowIfNullOrWhiteSpace(address);
            var matches = configuration.Mappings.Where(mapping =>
                string.Equals(mapping.Source, source, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(mapping.Address, address, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (statusMappings.Length != 1 || matches.Length != 1 ||
                matches[0] != statusMappings[0] || matches[0].Type != SignalType.Enumeration ||
                matches[0].Invert || configuration.Mappings.Any(mapping => IsStateDrivingSignal(mapping.SignalKey)))
            {
                throw new InvalidOperationException(
                    "MOXA normalization requires one non-inverted Enumeration state.operational mapping " +
                    "and no Boolean state-driving mappings in that stream.");
            }
            result.Add(streamId, (source, address));
        }
        return result;
    }

    private static MachineSignalMappingDefinition[] ReadMappings(
        IConfigurationSection section)
    {
        var mappings = section.GetChildren()
            .Select(ReadMapping)
            .ToArray();

        ValidateStateMappings(mappings, section.Path);
        return mappings;
    }

    private static void ValidateStateMappings(
        IReadOnlyList<MachineSignalMappingDefinition> mappings,
        string configurationPath)
    {
        foreach (var mapping in mappings)
        {
            if (IsStateDrivingSignal(mapping.SignalKey) &&
                mapping.Type != SignalType.Digital)
            {
                throw new InvalidOperationException(
                    $"{configurationPath} maps canonical state signal " +
                    $"'{mapping.SignalKey}' as '{mapping.Type}'. " +
                    "Machine state projection currently requires state-driving " +
                    "canonical signals to use Digital Boolean semantics. " +
                    "Normalize the source value before mapping or omit the " +
                    "state-driving mapping.");
            }
        }
    }

    private static bool IsStateDrivingSignal(string signalKey) =>
        string.Equals(
            signalKey,
            CanonicalSignalKeys.Running,
            StringComparison.OrdinalIgnoreCase) ||
        string.Equals(
            signalKey,
            CanonicalSignalKeys.Idle,
            StringComparison.OrdinalIgnoreCase) ||
        string.Equals(
            signalKey,
            CanonicalSignalKeys.Fault,
            StringComparison.OrdinalIgnoreCase);

    private static MachineSignalMappingDefinition ReadMapping(
        IConfigurationSection section)
    {
        var typeText = section["Type"] ??
            throw new InvalidOperationException(
                $"{section.Path}:Type is required.");

        if (!Enum.TryParse<SignalType>(
                typeText,
                ignoreCase: true,
                out var type) ||
            !Enum.IsDefined(type))
        {
            throw new InvalidOperationException(
                $"{section.Path}:Type '{typeText}' is unsupported.");
        }

        return new MachineSignalMappingDefinition
        {
            Source = Required(section, "Source"),
            Address = Required(section, "Address"),
            SignalKey = Required(section, "SignalKey"),
            Type = type,
            Invert = bool.Parse(section["Invert"] ?? "false"),
        };
    }

    private static string Required(
        IConfigurationSection section,
        string name) =>
        section[name] ??
        throw new InvalidOperationException(
            $"{section.Path}:{name} is required.");
}
