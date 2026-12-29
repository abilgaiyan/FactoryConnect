using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Infrastructure;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlFullyQualifiedDowntimeIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    [Fact]
    public async Task CompleteDowntimeMatchesStrictInEveryReportingModeWithoutNewVerification()
    {
        var site = new SiteId("qualified-downtime-site");
        var line = new ProductionLineId("qualified-downtime-line");
        var day = new ProductionDayId(site, new DateOnly(2026, 10, 18));
        var start = new DateTimeOffset(2026, 10, 18, 0, 0, 0, TimeSpan.Zero);
        var shift = new ShiftOccurrenceId(site, new ShiftScheduleAssignmentId("qualified-downtime-schedule"),
            new ShiftId("qualified-downtime-shift"), start, start.AddHours(8));
        var first = await PublishMachineAsync(day, line, shift, 1);
        var second = await PublishMachineAsync(day, line, shift, 2);
        var query = new ProductionDayShiftOperationalMetricQuery(
            [first, second], OperationalMetricEvaluationContextKey.Unpartitioned);

        // Only the first result is explicitly verified. Pending authority must not
        // change qualified downtime quantities or trigger verification on read.
        var candidates = await new SqlServerDowntimePublishedCandidateReader(fixture.ConnectionString)
            .ReadAsync(first.Source.ProcessorId, first.Source.MachineId,
                [new OperationalMetricPeriodId.Shift(shift)], query.ContextKey, default);
        var candidate = Assert.Single(candidates);
        var identity = new HistoricalVerificationIdentity(first.Source.ProcessorId, candidate.Summary.SourceRevision,
            candidate.Summary.PublicationMetadata!, SqlServerHistoricalVerificationExecutor.VerificationContract);
        var verified = await new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString).ExecuteAsync(identity);
        Assert.Equal(HistoricalVerificationOutcome.Verified, verified.Outcome);

        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt;";
        var attempts = (long)(await count.ExecuteScalarAsync())!;

        using var strict = HistoricalProductionCompositionTests.CreateReportingProvider(
            fixture.ConnectionString, false, false, false);
        using var publishedOnly = HistoricalProductionCompositionTests.CreateReportingProvider(
            fixture.ConnectionString, true, false, false);
        using var statusAware = HistoricalProductionCompositionTests.CreateReportingProvider(
            fixture.ConnectionString, false, true, false);
        using var combined = HistoricalProductionCompositionTests.CreateReportingProvider(
            fixture.ConnectionString, true, true, false);
        using var defaults = HistoricalProductionCompositionTests.CreateReportingProvider(
            fixture.ConnectionString, null, null, null);
        using var strictDowntimeOverride = HistoricalProductionCompositionTests.CreateReportingProvider(
            fixture.ConnectionString, null, false, null);

        using var namedStrict = HistoricalProductionCompositionTests.CreateReportingProvider(
            fixture.ConnectionString, null, null, null, "Strict");
        using var namedOptimized = HistoricalProductionCompositionTests.CreateReportingProvider(
            fixture.ConnectionString, null, null, null, "Optimized");
        using var namedShadow = HistoricalProductionCompositionTests.CreateReportingProvider(
            fixture.ConnectionString, null, null, null, "Shadow");

        foreach (var level in new[] { DowntimeReportLevel.Machine, DowntimeReportLevel.Line, DowntimeReportLevel.Factory })
        {
            var baseline = await strict.GetRequiredService<DowntimeReportReader>().ReadAsync(query, level, default);
            Assert.Equal(level == DowntimeReportLevel.Machine ? 2 : 1, baseline.Count);
            foreach (var row in baseline)
            {
                Assert.Null(row.AvailabilityVerification);
                AssertTotals(row, level == DowntimeReportLevel.Machine
                    ? row.MachineId == first.Source.MachineId ? 1 : 2
                    : 3, level == DowntimeReportLevel.Machine ? 1 : 2);
                Assert.Equal(site, row.SiteId);
                Assert.Equal(day.BusinessDate, row.From);
                Assert.Equal(day.BusinessDate, row.Through);
                if (level == DowntimeReportLevel.Machine)
                {
                    Assert.True(row.MachineId == first.Source.MachineId || row.MachineId == second.Source.MachineId);
                    Assert.Null(row.ProductionLineId);
                }
                else
                {
                    Assert.Null(row.MachineId);
                    Assert.Equal(level == DowntimeReportLevel.Line ? (ProductionLineId?)line : null, row.ProductionLineId);
                }
            }
            if (level == DowntimeReportLevel.Machine)
            {
                Assert.Single(baseline, row => row.MachineId == first.Source.MachineId);
                Assert.Single(baseline, row => row.MachineId == second.Source.MachineId);
            }

            foreach (var (provider, aware) in new[]
                {
                    (publishedOnly, false), (statusAware, true), (combined, true), (defaults, true),
                    (strictDowntimeOverride, false), (namedStrict, false), (namedOptimized, true), (namedShadow, false)
                })
            {
                var actual = await provider.GetRequiredService<DowntimeReportReader>().ReadAsync(query, level, default);
                Assert.Equal(baseline.Count, actual.Count);
                foreach (var expected in baseline)
                {
                    var row = Assert.Single(actual, item => item.MachineId == expected.MachineId &&
                        item.ProductionLineId == expected.ProductionLineId && item.SiteId == expected.SiteId);
                    Assert.Equal(expected with { Metrics = null },
                        row with { Metrics = null, AvailabilityVerification = null });
                    var expectedMetrics = Assert.IsType<DowntimeReconciliationResult>(expected.Metrics);
                    var metrics = Assert.IsType<DowntimeReconciliationResult>(row.Metrics);
                    Assert.Equal(expectedMetrics.Classified.ToArray(), metrics.Classified.ToArray());
                    Assert.Equal(expectedMetrics.UnclassifiedSeconds, metrics.UnclassifiedSeconds);

                    DowntimeAvailabilityVerification? expectedVerification = !aware ? null :
                        level != DowntimeReportLevel.Machine ? new(0, 1, 1, 0, 0) :
                        row.MachineId == first.Source.MachineId ? new(0, 0, 1, 0, 0) : new(0, 1, 0, 0, 0);
                    Assert.Equal(expectedVerification, row.AvailabilityVerification);
                }
            }
        }
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
        Assert.Equal(attempts, (long)(await count.ExecuteScalarAsync())!);
    }

    private static void AssertTotals(DowntimeReport row, int scale, int occurrences)
    {
        Assert.Equal(occurrences, row.ExpectedOccurrences);
        Assert.Equal(occurrences, row.QualifiedOccurrences);
        var metrics = Assert.IsType<DowntimeReconciliationResult>(row.Metrics);
        var classified = Assert.Single(metrics.Classified);
        Assert.Equal("qualified-stop", classified.ReasonCode);
        Assert.Equal(20m * scale, classified.Seconds);
        Assert.Equal(10m * scale, metrics.UnclassifiedSeconds);
        Assert.Equal(30m * scale, metrics.Classified.Sum(item => item.Seconds) + metrics.UnclassifiedSeconds);
    }

    private async Task<ProductionDayShiftReportingSource> PublishMachineAsync(
        ProductionDayId day, ProductionLineId line, ShiftOccurrenceId shift, int scale)
    {
        var machine = new MachineId(Guid.NewGuid());
        var company = new CompanyId("qualified-downtime-company");
        var stream = new ObservationStreamId(machine, "qualified-downtime-activity");
        var stateProcessor = new ObservationProcessorId("qualified-downtime-state-" + machine.Value);
        var contextProcessor = new ObservationProcessorId("qualified-downtime-context-" + machine.Value);
        var inputStream = MetricInputStreamId.ForMachine(machine);
        var aggregationProcessor = new MetricAggregationProcessorId("qualified-downtime-aggregation-" + machine.Value);
        var plan = new PlannedProductionScheduleAssignmentId("qualified-downtime-plan");
        var contexts = new List<ContextualizedActivityInterval>();
        var eligibility = new List<ProductionTimeEligibilityInterval>();
        var inputs = new List<DurableMetricInputAppend>();

        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT dbo.ObservationStreamCheckpoint
                    (MachineId, StreamKeyBinary, StreamKey, InstanceId, NextSequence)
                VALUES (@Machine, @StreamBinary, @Stream, 1, 1);
                """;
            command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = machine.Value;
            command.Parameters.Add("@StreamBinary", SqlDbType.VarBinary, 512).Value = OrdinalStringKeyCodec.Encode(stream.StreamKey);
            command.Parameters.Add("@Stream", SqlDbType.NVarChar, 256).Value = stream.StreamKey;
            await command.ExecuteNonQueryAsync();
        }

        var stateStore = new SqlServerMachineStateActivityAuthorityStore(fixture.ConnectionString);
        var start = shift.StartsAtUtc;
        ulong position = 0;
        foreach (var (state, key, duration) in new[]
        {
            (MachineState.Running, MetricInputFactKeys.RunningDuration, 60),
            (MachineState.Stopped, MetricInputFactKeys.StoppedDuration, 20),
            (MachineState.Idle, MetricInputFactKeys.IdleDuration, 10)
        })
        {
            position++;
            var end = start.AddSeconds(duration * scale);
            var sourcePosition = new ObservationPosition(position);
            var period = new DurableMachineActivityPeriod(stateProcessor, sourcePosition, stream, 1, position,
                new MachineActivityPeriod(machine, state, start, end));
            var published = await stateStore.PublishAsync(new MachineStateActivityAuthorityPublication(
                position == 1 ? null : new ObservationPosition(position - 1),
                position == 1 ? null : new StateProjectionAuthorityRevision(position - 2),
                new MachineStateActivityProjection(stateProcessor, stream, sourcePosition, [], state, state, end),
                [], [period], new EvaluationAuthorityReplayIdentity(stateProcessor, stream, sourcePosition,
                    state, 1, new CurrentStatePolicyReference("continuity/default", "1.0"))));
            Assert.IsType<MachineStateActivityAuthorityPublicationAccepted>(published);

            var context = new ContextualizedActivityInterval
            {
                Id = new ContextualizedActivityIntervalId(Guid.NewGuid().ToString()),
                SourceProcessorId = stateProcessor, SourceStreamId = stream, SourcePosition = sourcePosition,
                SourceInstanceId = 1, SourceSequence = position, CompanyId = company, SiteId = day.SiteId,
                ProductionLineId = line, MachineId = machine, State = state,
                StartsAtUtc = start, EndsAtUtc = end, ShiftId = shift.ShiftId,
                ShiftScheduleAssignmentId = shift.ShiftScheduleAssignmentId
            };
            contexts.Add(context);
            var eligible = new ProductionTimeEligibilityInterval
            {
                Id = new ProductionTimeEligibilityIntervalId(Guid.NewGuid().ToString()),
                SourceContextualizedActivityIntervalId = context.Id, CompanyId = company, SiteId = day.SiteId,
                ProductionLineId = line, MachineId = machine, State = state,
                StartsAtUtc = start, EndsAtUtc = end, ShiftId = shift.ShiftId,
                ShiftScheduleAssignmentId = shift.ShiftScheduleAssignmentId,
                IsPlannedProductionTime = true, PlannedProductionScheduleAssignmentId = plan
            };
            eligibility.Add(eligible);

            foreach (var factKey in new[] { MetricInputFactKeys.PlannedProductionDuration, key })
            {
                var fact = new DurableMetricInputFact
                {
                    Id = new MetricInputFactId(Guid.NewGuid().ToString()), Key = factKey,
                    Value = duration * scale, Unit = MetricInputFactUnits.Seconds,
                    StartsAtUtc = start, EndsAtUtc = end, CompanyId = company, SiteId = day.SiteId,
                    ProductionLineId = line, MachineId = machine, ShiftId = shift.ShiftId,
                    ShiftScheduleAssignmentId = shift.ShiftScheduleAssignmentId,
                    IsPlannedProductionTime = true, PlannedProductionScheduleAssignmentId = plan,
                    SourceEligibilityIntervalId = eligible.Id, SourceContextualizedActivityIntervalId = context.Id
                };
                inputs.Add(new DurableMetricInputAppend(inputStream, fact, shift, day));
            }

            if (state == MachineState.Stopped)
            {
                // Seed an approved explanation in this isolated database, bound
                // to the exact durable activity identity. Idle remains unclassified.
                await using var approval = connection.CreateCommand();
                approval.CommandText = """
                    DECLARE @Explanation uniqueidentifier = NEWID();
                    INSERT dbo.SupervisorDowntimeExplanation
                        (ExplanationId, MachineId, StateProcessorId, ObservationPosition, ActivityStartsAtUtc,
                         ActivityEndsAtUtc, ReasonCode, Explanation, EnteredBy, EnteredAtUtc)
                    VALUES (@Explanation, @Machine, @Processor, @Position, @Start, @End,
                        N'qualified-stop', N'Fixture stoppage', N'fixture-supervisor', @End);
                    INSERT dbo.SupervisorDowntimeExplanationReview
                        (ExplanationId, DecisionId, Decision, Reason, ReviewedBy, ReviewedAtUtc)
                    VALUES (@Explanation, NEWID(), N'Approved', N'Fixture review', N'fixture-reviewer', @End);
                    """;
                approval.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = machine.Value;
                approval.Parameters.Add("@Processor", SqlDbType.NVarChar, 200).Value = stateProcessor.Value;
                approval.Parameters.Add("@Position", SqlDbType.BigInt).Value = (long)position;
                approval.Parameters.Add("@Start", SqlDbType.DateTimeOffset).Value = start;
                approval.Parameters.Add("@End", SqlDbType.DateTimeOffset).Value = end;
                await approval.ExecuteNonQueryAsync();
            }
            start = end;
        }

        await new SqlServerProductionContextProcessingStore(fixture.ConnectionString).CommitAsync(
            new ProductionContextProcessingCommit
            {
                ExpectedCheckpoint = null,
                NextCheckpoint = new ObservationProcessingCheckpoint(contextProcessor, stream, new ObservationPosition(position)),
                ContextualizedActivity = contexts,
                EligibilityIntervals = eligibility,
                MetricFacts = inputs.Select(input => input.Fact).ToArray(),
                MetricInputs = inputs
            }, default);

        var persisted = await new SqlServerMetricInputStore(fixture.ConnectionString)
            .ReadAsync(new MetricInputReadRequest(inputStream, null, 20), default);
        Assert.Equal(6, persisted.Facts.Count);
        var cut = new MetricAggregationCheckpoint(aggregationProcessor, inputStream, persisted.Facts[^1].Position);
        await new SqlServerMetricAggregationStore(fixture.ConnectionString)
            .CommitAsync(new(aggregationProcessor, null, cut, persisted.Facts), default);

        ReadOnlyMemory<byte> envelope;
        await using (var tx = connection.BeginTransaction(IsolationLevel.Serializable))
        {
            var key = new OperationalMetricEvaluationKey(machine, new OperationalMetricPeriodId.Shift(shift),
                BuiltInOperationalMetricDefinitions.AvailabilityId, OperationalMetricEvaluationContextKey.Unpartitioned);
            var result = await SqlContainmentHistoricalResultValidator.ReconstructAsync(connection, tx, key, cut, default);
            Assert.Equal(OperationalMetricEvaluationStatus.Calculated, result.Status);
            Assert.Equal(0.66666667m, result.Value);
            envelope = OperationalMetricDependencySnapshotV2Codec.Encode(result);
        }
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync([envelope], null, default);
        var batch = ContainmentArchiveBatch.Preflight([envelope]);
        var roster = new MachineShiftOccurrenceRoster(machine, line, day, new MachineShiftOccurrenceRosterRevision(1),
            [new(machine, line, shift, day)]);
        await new SqlServerMachineShiftOccurrenceRosterStore(fixture.ConnectionString).CommitAsync(new(null, roster), default);
        return new(new OperationalMetricReportingSource(machine, batch.Processor), day);
    }
}
