using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FactoryConnect.Abstractions;
using FactoryConnect.Api.Reporting;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlContainmentVerifiedReadIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    private async Task<ContainmentArchiveBatch> Publish()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        return ContainmentArchiveBatch.Preflight(envelopes);
    }
    private SqlServerOperationalMetricProjectionQueryReader Reader => new(fixture.ConnectionString);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CandidateWindowMatchesAuthoritativePublicationInSameTransaction(bool day)
    {
        var envelopes = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateVerifiedReadEvidenceAsync(day);
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            async (connection, transaction, token) =>
            {
                var period = batch.Results[0].Document.Key.PeriodId;
                var payloads = period switch
                {
                    OperationalMetricPeriodId.ProductionDay productionDay => await SqlContainmentVerifiedRead.ReadPublishedDayWindowAsync(
                        connection, transaction, batch.Processor, productionDay.ProductionDayId.BusinessDate,
                        productionDay.ProductionDayId.BusinessDate.AddDays(1), token),
                    OperationalMetricPeriodId.Shift shift => await SqlContainmentVerifiedRead.ReadPublishedShiftWindowAsync(
                        connection, transaction, batch.Processor, shift.ShiftOccurrenceId.StartsAtUtc,
                        shift.ShiftOccurrenceId.StartsAtUtc.AddTicks(1), token),
                    _ => throw new InvalidOperationException("Unexpected fixture period.")
                };
                var authoritative = await SqlContainmentVerifiedRead.TryReadAsync(connection, transaction, batch.Processor, token);
                Assert.NotNull(authoritative);
                var expected = authoritative.Projections.Where(p => p.Key.PeriodId == period).ToDictionary(p => p.Key);
                var details = SqlContainmentVerifiedRead.MaterializePublishedCandidateDetails(batch.Processor, payloads, token);
                Assert.Equal(5, expected.Count);
                Assert.Equal(expected.Count, details.Count);
                foreach (var detail in details)
                {
                    var projection = expected[detail.Summary.Key];
                    Assert.Equal(new OperationalMetricProjectionSummary(projection), detail.Summary);
                    var published = Assert.Single(batch.Results, r => r.Document.Key == detail.Summary.Key);
                    Assert.Equal(published.Payload, OperationalMetricDependencySnapshotV2Codec.Encode(detail.Evidence));
                }
                return true;
            }, default);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CandidateAggregateOperandsMatchAuthoritativeEvidence(bool exactDependencies)
    {
        var envelopes = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateVerifiedReadEvidenceAsync(false);
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        var period = Assert.IsType<OperationalMetricPeriodId.Shift>(batch.Results[0].Document.Key.PeriodId);
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        var reader = new OperationalMetricReportReader(Reader);
        var report = await reader.ReadShiftAsync(batch.Processor, batch.Results[0].Document.Key.MachineId,
            period.ShiftOccurrenceId, OperationalMetricEvaluationContextKey.Unpartitioned, default);
        Assert.NotNull(report);
        var expected = Assert.Single(await new AggregateOeeEvidenceReader(reader)
            .ReadManyAsync([report], default, exactDependencies));
        await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            async (connection, transaction, token) =>
            {
                var payloads = await SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(connection,
                    transaction, batch.Processor, batch.Results.Select(r => r.Document.Key).ToArray(), token);
                var details = SqlContainmentVerifiedRead.MaterializePublishedCandidateDetails(batch.Processor, payloads, token);
                Assert.Equal(batch.Results.Count, details.Count);
                var actual = SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, details, exactDependencies);
                Assert.Equal(expected, actual);
                Assert.Null(SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, [], exactDependencies));
                return true;
            }, default);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CandidateCalculatedAggregateOperandsMatchAuthoritativeEvidence(bool exactDependencies)
    {
        var envelopes = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateVerifiedReadEvidenceAsync(false, unavailable: false);
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        var period = Assert.IsType<OperationalMetricPeriodId.Shift>(batch.Results[0].Document.Key.PeriodId);
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        var reader = new OperationalMetricReportReader(Reader);
        var report = await reader.ReadShiftAsync(batch.Processor, batch.Results[0].Document.Key.MachineId,
            period.ShiftOccurrenceId, OperationalMetricEvaluationContextKey.Unpartitioned, default);
        Assert.NotNull(report);
        var expected = Assert.Single(await new AggregateOeeEvidenceReader(reader)
            .ReadManyAsync([report], default, exactDependencies));
        Assert.Equal(new AggregateOeeOperands(10m, 20m, 4m, 2m, 2m), expected);
        var publishedReader = new AggregateOeeEvidenceReader(
            reader,
            new SqlServerAggregateOeePublishedEvidenceReader(
                fixture.ConnectionString));

        var publishedOperands = await publishedReader.ReadManyAsync(
            [report, null, report], default, exactDependencies);

        Assert.Equal(3, publishedOperands.Count);
        Assert.Equal(expected, publishedOperands[0]);
        Assert.Null(publishedOperands[1]);
        Assert.Equal(expected, publishedOperands[2]);
        await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            async (connection, transaction, token) =>
            {
                var payloads = await SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(connection,
                    transaction, batch.Processor, batch.Results.Select(r => r.Document.Key).ToArray(), token);
                var details = SqlContainmentVerifiedRead.MaterializePublishedCandidateDetails(batch.Processor, payloads, token);
                Assert.Equal(batch.Results.Count, details.Count);
                var actual = SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, details, exactDependencies);
                Assert.NotNull(actual);
                Assert.Equal(expected, actual);
                Assert.Null(SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, [], exactDependencies));
                return true;
            }, default);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CandidateRejectsDuplicateAndContradictoryAggregateEvidence(bool exactDependencies)
    {
        var envelopes = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateVerifiedReadEvidenceAsync(false, unavailable: false);
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        var period = Assert.IsType<OperationalMetricPeriodId.Shift>(batch.Results[0].Document.Key.PeriodId);
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        var reader = new OperationalMetricReportReader(Reader);
        var report = await reader.ReadShiftAsync(batch.Processor, batch.Results[0].Document.Key.MachineId,
            period.ShiftOccurrenceId, OperationalMetricEvaluationContextKey.Unpartitioned, default);
        Assert.NotNull(report);
        var expected = Assert.Single(await new AggregateOeeEvidenceReader(reader)
            .ReadManyAsync([report], default, exactDependencies));
        Assert.Equal(new AggregateOeeOperands(10m, 20m, 4m, 2m, 2m), expected);
        await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            async (connection, transaction, token) =>
            {
                var payloads = await SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(connection,
                    transaction, batch.Processor, batch.Results.Select(r => r.Document.Key).ToArray(), token);
                var details = SqlContainmentVerifiedRead.MaterializePublishedCandidateDetails(batch.Processor, payloads, token);
                Assert.Equal(batch.Results.Count, details.Count);
                var actual = SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, details, exactDependencies);
                Assert.NotNull(actual);
                Assert.Equal(expected, actual);
                Assert.Throws<ContainmentHistoricalIntegrityException>(() =>
                    SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, [.. details, details[0]], exactDependencies));
                var oee = Assert.Single(details, x => x.Evidence.Key.DefinitionId == BuiltInOperationalMetricDefinitions.OeeId);
                var doc = oee.Evidence;
                var stale = new MetricAggregationCheckpoint(doc.SourceRevision.ProcessorId, doc.SourceRevision.StreamId,
                    new MetricInputPosition(doc.SourceRevision.Position.Value + 1));
                var changed = new ContainmentResultDocument(doc.ProcessorId, doc.Key, doc.Status, doc.Value,
                    doc.Unit, doc.ReasonCode, doc.ReasonOperandName, stale, doc.Authority, doc.Witness, doc.Components, doc.Dependencies);
                var mismatched = details.Select(x => x == oee ? x with { Evidence = changed } : x).ToArray();
                Assert.Null(SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, mismatched, exactDependencies));
                var noDependencies = new ContainmentResultDocument(doc.ProcessorId, doc.Key, doc.Status, doc.Value,
                    doc.Unit, doc.ReasonCode, doc.ReasonOperandName, doc.SourceRevision, doc.Authority, doc.Witness, doc.Components, []);
                var incomplete = details.Select(x => x == oee ? x with { Evidence = noDependencies } : x).ToArray();
                Assert.Equal(exactDependencies ? null : expected,
                    SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, incomplete, exactDependencies));
                Assert.Null(SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, [], exactDependencies));
                return true;
            }, default);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CandidateZeroProductionAndMissingEvidenceRemainDistinct(bool exactDependencies)
    {
        var envelopes = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateVerifiedReadEvidenceAsync(false, unavailable: false, quantityShape: "zero");
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        var period = Assert.IsType<OperationalMetricPeriodId.Shift>(batch.Results[0].Document.Key.PeriodId);
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        var reader = new OperationalMetricReportReader(Reader);
        var report = await reader.ReadShiftAsync(batch.Processor, batch.Results[0].Document.Key.MachineId,
            period.ShiftOccurrenceId, OperationalMetricEvaluationContextKey.Unpartitioned, default);
        Assert.NotNull(report);
        var expected = Assert.Single(await new AggregateOeeEvidenceReader(reader)
            .ReadManyAsync([report], default, exactDependencies));
        Assert.Equal(new AggregateOeeOperands(10m, 20m, 0m, 0m, 0m), expected);
        await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            async (connection, transaction, token) =>
            {
                var payloads = await SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(connection,
                    transaction, batch.Processor, batch.Results.Select(r => r.Document.Key).ToArray(), token);
                var details = SqlContainmentVerifiedRead.MaterializePublishedCandidateDetails(batch.Processor, payloads, token);
                Assert.Equal(batch.Results.Count, details.Count);
                var actual = SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, details, exactDependencies);
                Assert.NotNull(actual);
                Assert.Equal(expected, actual);
                Assert.Null(SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, [], exactDependencies));
                foreach (var definition in new[] { BuiltInOperationalMetricDefinitions.AvailabilityId,
                    BuiltInOperationalMetricDefinitions.PerformanceId, BuiltInOperationalMetricDefinitions.QualityId,
                    BuiltInOperationalMetricDefinitions.OeeId })
                {
                    var incomplete = details.Where(d => d.Evidence.Key.DefinitionId != definition).ToArray();
                    Assert.Equal(details.Count - 1, incomplete.Length);
                    var missing = SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, incomplete, exactDependencies);
                    Assert.Null(missing);
                    Assert.Equal(new AggregateOeeResult(null, null, null, null),
                        AggregateOeeCalculator.Calculate([new AggregateOeeOperands(10m, 20m, 4m, 2m, 2m), missing]));
                }
                return true;
            }, default);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Fact]
    public async Task CandidateWeightedFactoryOperandsMatchAcrossMachinesAndShifts()
    {
        var source = new SqlContainmentHistoricalResultIntegrationTests(fixture);
        var expected = new List<AggregateOeeOperands?>();
        var actual = new List<AggregateOeeOperands?>();
        var reader = new OperationalMetricReportReader(Reader);
        foreach (var larger in new[] { false, true })
        {
            var envelopes = await source.CreateWeightedEvidenceAsync(larger);
            await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
            var batch = ContainmentArchiveBatch.Preflight(envelopes);
            await using var c = fixture.CreateConnection(); await c.OpenAsync();
            var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
            var groups = batch.Results.GroupBy(r => r.Document.Key.PeriodId).ToArray();
            Assert.Equal(2, groups.Length);
            foreach (var group in groups)
            {
                var period = Assert.IsType<OperationalMetricPeriodId.Shift>(group.Key);
                var report = await reader.ReadShiftAsync(batch.Processor, group.First().Document.Key.MachineId,
                    period.ShiftOccurrenceId, OperationalMetricEvaluationContextKey.Unpartitioned, default);
                Assert.NotNull(report);
                var operand = Assert.Single(await new AggregateOeeEvidenceReader(reader).ReadManyAsync([report], default, true));
                Assert.NotNull(operand);
                expected.Add(operand);
                await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
                    async (connection, transaction, token) =>
                    {
                        var payloads = await SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(connection, transaction,
                            batch.Processor, group.Select(r => r.Document.Key).ToArray(), token);
                        var details = SqlContainmentVerifiedRead.MaterializePublishedCandidateDetails(batch.Processor, payloads, token);
                        var candidate = SqlContainmentVerifiedRead.MaterializePublishedCandidateOperands(report, details, true);
                        Assert.Equal(operand, candidate);
                        actual.Add(candidate);
                        return true;
                    }, default);
            }
            Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
        }
        Assert.Equal(4, actual.Count);
        Assert.Equal(600m, actual.Sum(x => x!.PlannedOperatingTime));
        Assert.Equal(440m, actual.Sum(x => x!.ActualProductionTime));
        Assert.Equal(340m, actual.Sum(x => x!.IdealProductionDuration));
        Assert.Equal(170m, actual.Sum(x => x!.TotalQuantity));
        Assert.Equal(153m, actual.Sum(x => x!.GoodQuantity));
        var result = AggregateOeeCalculator.Calculate(actual);
        Assert.Equal(AggregateOeeCalculator.Calculate(expected), result);
        Assert.Equal(new AggregateOeeResult(0.73333333m, 0.77272727m, 0.9m, 0.51m), result);
    }

    [Fact]
    public async Task CandidateDetailsPreservePublishedEvidenceWithoutWrites()
    {
        var batch = await Publish();
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        var payloads = await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            (connection, transaction, token) => SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(
                connection, transaction, batch.Processor, batch.Results.Select(result => result.Document.Key).ToArray(), token), default);
        var details = SqlContainmentVerifiedRead.MaterializePublishedCandidateDetails(batch.Processor, payloads, default);
        Assert.Equal(batch.Results.Count, details.Count);
        foreach (var detail in details)
        {
            Assert.Equal(payloads[detail.Summary.Key], OperationalMetricDependencySnapshotV2Codec.Encode(detail.Evidence));
            var projection = await Reader.ReadDetailAsync(batch.Processor, detail.Summary.Key, default);
            Assert.NotNull(projection);
            Assert.Equal(new OperationalMetricProjectionSummary(projection), detail.Summary);
            Compare(detail.Evidence, projection);
        }
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));

        static void Compare(ContainmentResultDocument document, OperationalMetricProjection projection)
        {
            Assert.Equal(projection.ProcessorId, document.ProcessorId);
            Assert.Equal(projection.Key, document.Key);
            Assert.Equal(projection.SourceRevision, document.SourceRevision);
            Assert.Equal(projection.Status, document.Status);
            Assert.Equal(projection.Value, document.Value);
            Assert.Equal(projection.Unit, document.Unit);
            Assert.Equal(projection.ReasonCode, document.ReasonCode);
            Assert.Equal(projection.ReasonOperandName, document.ReasonOperandName);
            Assert.Equal(projection.OperandEvidence.OrderBy(e => e.OperandName, StringComparer.Ordinal),
                document.Components.OrderBy(e => e.OperandName, StringComparer.Ordinal));
            Assert.Equal(projection.DependencyEvidence.Count, document.Dependencies.Count);
            foreach (var dependency in document.Dependencies)
            {
                var expected = Assert.Single(projection.DependencyEvidence, e => e.OperandName == dependency.OperandName);
                Assert.Equal(expected.DefinitionId, dependency.DefinitionId);
                Compare(dependency.Result, expected.Projection);
            }
            if (projection.AvailabilityScopeConflictEvidence is { } witness)
            {
                Assert.NotNull(document.Witness);
                Assert.Equal(OperationalMetricConflictWitnessV1Codec.Encode(ContainmentWitnessDocument.FromEvidence(witness)),
                    OperationalMetricConflictWitnessV1Codec.Encode(document.Witness));
            }
            else Assert.Null(document.Witness);
        }
    }

    [Fact]
    public async Task CandidateSummariesMatchAuthoritativeDetailsWithoutWrites()
    {
        var batch = await Publish();
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        var payloads = await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            (connection, transaction, token) => SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(
                connection, transaction, batch.Processor, batch.Results.Select(result => result.Document.Key).ToArray(), token), default);
        var summaries = SqlContainmentVerifiedRead.MaterializePublishedCandidateSummaries(batch.Processor, payloads, default);
        Assert.Equal(batch.Results.Count, summaries.Count);
        foreach (var summary in summaries)
        {
            var projection = await Reader.ReadDetailAsync(batch.Processor, summary.Key, default);
            Assert.NotNull(projection);
            Assert.Equal(new OperationalMetricProjectionSummary(projection), summary);
        }
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Fact]
    public async Task CandidateShiftWindowUsesInclusiveStartAndExclusiveEndWithoutWrites()
    {
        var batch = await Publish();
        var shifts = batch.Results.Where(result => result.Document.Key.PeriodId is OperationalMetricPeriodId.Shift).ToArray();
        Assert.NotEmpty(shifts);
        var start = ((OperationalMetricPeriodId.Shift)shifts[0].Document.Key.PeriodId).ShiftOccurrenceId.StartsAtUtc;
        var end = start.AddTicks(1);
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        var actual = await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            (connection, transaction, token) => SqlContainmentVerifiedRead.ReadPublishedShiftWindowAsync(
                connection, transaction, batch.Processor, start, end, token), default);
        var expected = shifts.Where(result => ((OperationalMetricPeriodId.Shift)result.Document.Key.PeriodId)
            .ShiftOccurrenceId.StartsAtUtc == start).ToArray();
        Assert.Equal(expected.Length, actual.Count);
        foreach (var result in expected) Assert.Equal(result.Payload.ToArray(), actual[result.Document.Key]);
        var excluded = await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            (connection, transaction, token) => SqlContainmentVerifiedRead.ReadPublishedShiftWindowAsync(
                connection, transaction, batch.Processor, start.AddTicks(-1), start, token), default);
        Assert.Empty(excluded);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Fact]
    public async Task BatchedCandidateReturnsExactPublishedEnvelopesWithoutWrites()
    {
        var batch = await Publish();
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        var keys = batch.Results.Select(result => result.Document.Key).ToArray();
        var actual = await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            (connection, transaction, token) => SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(
                connection, transaction, batch.Processor, keys.Concat(keys).ToArray(), token), default);
        Assert.Equal(keys.Length, actual.Count);
        foreach (var result in batch.Results)
            Assert.Equal(result.Payload.ToArray(), actual[result.Document.Key]);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Fact]
    public async Task IndexedCandidateReturnsPublishedCanonicalEnvelopeWithoutWrites()
    {
        var batch = await Publish();
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        foreach (var result in batch.Results)
        {
            var actual = await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
                (connection, transaction, token) => SqlContainmentVerifiedRead.ReadPublishedCandidateAsync(
                    connection, transaction, batch.Processor, result.Document.Key, token), default);
            Assert.NotNull(actual);
            Assert.Equal(result.Payload.ToArray(), actual);
            Assert.NotNull(await Reader.ReadDetailAsync(batch.Processor, result.Document.Key, default));
        }
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Fact]
    public async Task DetailSummaryAndCheckpointReturnVerifiedWitnessAndRecursiveOeeWithoutWrites()
    {
        var batch = await Publish();
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        foreach (var result in batch.Results)
        {
            var projection = await Reader.ReadDetailAsync(batch.Processor, result.Document.Key, default);
            Assert.NotNull(projection); Assert.Equal(AvailabilityContainmentV1.PolicyId, projection.EvaluationPolicyId);
            Assert.Equal(batch.Cut, projection.SourceRevision); Assert.Equal(OperationalMetricEvaluationStatus.Unavailable, projection.Status);
            Assert.Null(projection.Value);
            if (projection.Key.DefinitionId == BuiltInOperationalMetricDefinitions.AvailabilityId)
            {
                Assert.Equal(OperationalMetricEvaluationReasonCode.RunningOutsidePlannedProduction, projection.ReasonCode);
                Assert.NotNull(projection.AvailabilityScopeConflictEvidence);
                Assert.Equal(result.Document.Witness!.Contribution, projection.AvailabilityScopeConflictEvidence.Contribution);
            }
            else
            {
                Assert.Equal(3, projection.DependencyEvidence.Count);
                var availability = projection.DependencyEvidence.Single(d => d.DefinitionId == BuiltInOperationalMetricDefinitions.AvailabilityId).Projection;
                Assert.NotNull(availability.AvailabilityScopeConflictEvidence);
            }
        }
        var first = batch.Results[0].Document;
        var summaries = await Reader.ReadPeriodSummariesAsync(batch.Processor, first.Key.MachineId, first.Key.PeriodId, first.Key.ContextKey, default);
        Assert.Equal(2, summaries.Count); Assert.All(summaries, s => Assert.Equal(batch.Cut, s.SourceRevision));
        var checkpoint = await new SqlServerOperationalMetricProjectionStore(fixture.ConnectionString).ReadCheckpointAsync(batch.Processor, batch.Cut.StreamId, default);
        Assert.NotNull(checkpoint); Assert.Equal(batch.Cut, checkpoint.SourceRevision);
        Assert.Equal(2, checkpoint.BatchManifest.ProjectionKeys.Count);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task EveryBuiltInMetricIsVerifiedAtShiftAndProductionDay(bool day)
    {
        var envelopes = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateVerifiedReadEvidenceAsync(day);
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        foreach (var result in batch.Results)
        {
            var actual = await Reader.ReadDetailAsync(batch.Processor, result.Document.Key, default);
            Assert.NotNull(actual); Assert.Equal(result.Document.Status, actual.Status); Assert.Equal(result.Document.Value, actual.Value);
            Assert.Equal(result.Document.ReasonCode, actual.ReasonCode); Assert.Equal(AvailabilityContainmentV1.PolicyId, actual.EvaluationPolicyId);
        }
        var first = batch.Results[0].Document;
        var summaries = await Reader.ReadPeriodSummariesAsync(batch.Processor, first.Key.MachineId, first.Key.PeriodId, first.Key.ContextKey, default);
        Assert.Equal(5, summaries.Count);
        Assert.Equal(0.5m, summaries.Single(s => s.Key.DefinitionId == BuiltInOperationalMetricDefinitions.UtilizationId).Value);
        Assert.Equal(0.4m, summaries.Single(s => s.Key.DefinitionId == BuiltInOperationalMetricDefinitions.PerformanceId).Value);
        Assert.Equal(1m, summaries.Single(s => s.Key.DefinitionId == BuiltInOperationalMetricDefinitions.QualityId).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualDetailReaderWaitsForAtomicPublicationAndCancellationDoesNotExposePartialRows(bool multiPeriod)
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, timeout.Token, async (stage, ct) =>
        { if (stage == ContainmentPublicationStage.ProjectionsWritten) { reached.SetResult(); await release.Task.WaitAsync(ct); } });
        await reached.Task.WaitAsync(timeout.Token);
        using var cancelRead = new CancellationTokenSource();
        var key = batch.Results[0].Document.Key;
        Task reading = multiPeriod
            ? Reader.ReadPeriodsSummariesAsync(batch.Processor, key.MachineId, [key.PeriodId], key.ContextKey, cancelRead.Token).AsTask()
            : Reader.ReadDetailAsync(batch.Processor, key, cancelRead.Token).AsTask();
        try
        {
            await using var monitor = fixture.CreateConnection(); await monitor.OpenAsync(timeout.Token);
            await using var probe = monitor.CreateCommand();
            probe.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND blocking_session_id<>0 AND wait_type LIKE 'LCK_M_%';";
            var deadline = System.Diagnostics.Stopwatch.StartNew(); var observed = false;
            while (deadline.Elapsed < TimeSpan.FromSeconds(10))
            {
                if ((int)(await probe.ExecuteScalarAsync(timeout.Token))! > 0) { observed = true; break; }
                await Task.Delay(25, timeout.Token);
            }
            Assert.True(observed, "The actual reporting reader must block behind partial publication.");
            cancelRead.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        }
        finally { release.TrySetResult(); await writer; }
        var published = await Reader.ReadDetailAsync(batch.Processor, batch.Results[0].Document.Key, default);
        Assert.NotNull(published); Assert.Equal(batch.Cut, published.SourceRevision);
    }

    [Fact]
    public async Task ExactProcessorReadsKeepLegacyAndContainmentSeparateAndAbsentProcessorReturnsNothing()
    {
        var batch = await Publish(); var first = batch.Results[0].Document;
        var legacyId = new OperationalMetricProjectionProcessorId($"operational-metrics:{first.Key.MachineId.Value}:builtins-v1");
        var legacy = new OperationalMetricProjection(legacyId, first.Key, OperationalMetricEvaluationStatus.Calculated, 0.5m,
            "ratio", null, null, batch.Cut, [], []);
        var store = new SqlServerOperationalMetricProjectionStore(fixture.ConnectionString);
        var checkpoint = new OperationalMetricProjectionCheckpoint(legacyId, batch.Cut, new OperationalMetricProjectionBatchManifest([first.Key]));
        await store.CommitAsync(new(legacyId, null, checkpoint, [legacy]), default);
        var original = await Reader.ReadDetailAsync(legacyId, first.Key, default);
        Assert.NotNull(original); Assert.Equal(0.5m, original.Value); Assert.Null(original.EvaluationPolicyId);
        Assert.Equal(OperationalMetricPublicationMetadata.Legacy, original.PublicationMetadata);
        var contained = await Reader.ReadDetailAsync(batch.Processor, first.Key, default);
        Assert.NotNull(contained); Assert.Null(contained.Value); Assert.Equal(AvailabilityContainmentV1.PolicyId, contained.EvaluationPolicyId);
        Assert.Equal(2, contained.PublicationMetadata!.PublicationFormatVersion);
        Assert.Equal(Convert.ToHexString(batch.Results[0].Id), contained.PublicationMetadata.ResultId);
        Assert.Null(await Reader.ReadDetailAsync(new OperationalMetricProjectionProcessorId("unregistered-exact-processor"), first.Key, default));
        Assert.Null(await Reader.ReadDetailAsync(AvailabilityContainmentV1.ProjectionProcessorId(new MachineId(Guid.NewGuid())), first.Key, default));
        var missingKey = new OperationalMetricEvaluationKey(first.Key.MachineId, first.Key.PeriodId, BuiltInOperationalMetricDefinitions.UtilizationId, first.Key.ContextKey);
        Assert.Null(await Reader.ReadDetailAsync(batch.Processor, missingKey, default));
    }

    [Fact]
    public async Task CandidateRetainsExactHistoricalCutsAfterPublicationAdvance()
    {
        var (first, next) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreatePublicationAdvanceEvidenceAsync();
        var prior = ContainmentArchiveBatch.Preflight(first);
        var proposed = ContainmentArchiveBatch.Preflight(next);
        var publisher = new SqlContainmentPublicationTransaction(fixture.ConnectionString);
        await publisher.PublishAsync(first, null, default);
        var expected = prior.Results.ToDictionary(r => r.Document.Key);
        await CheckAsync();
        await publisher.PublishAsync(next, new OperationalMetricProjectionCheckpoint(prior.Processor, prior.Cut,
            new OperationalMetricProjectionBatchManifest(prior.Results.Select(r => r.Document.Key))), default);
        foreach (var result in proposed.Results) expected[result.Document.Key] = result;
        Assert.Contains(expected.Values, r => r.Document.SourceRevision == prior.Cut);
        Assert.Contains(expected.Values, r => r.Document.SourceRevision == proposed.Cut);
        await CheckAsync();

        async Task CheckAsync()
        {
            await using var c = fixture.CreateConnection(); await c.OpenAsync();
            var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
            await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, prior.Processor,
                async (connection, transaction, token) =>
                {
                    var payloads = await SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(connection, transaction,
                        prior.Processor, expected.Keys.ToArray(), token);
                    var authoritative = await SqlContainmentVerifiedRead.TryReadAsync(connection, transaction, prior.Processor, token);
                    Assert.NotNull(authoritative);
                    var projections = authoritative.Projections.ToDictionary(p => p.Key);
                    Assert.Equal(expected.Count, projections.Count);
                    Assert.Equal(expected.Count, payloads.Count);
                    var details = SqlContainmentVerifiedRead.MaterializePublishedCandidateDetails(prior.Processor, payloads, token);
                    Assert.Equal(expected.Count, details.Count);
                    foreach (var detail in details)
                    {
                        var key = detail.Summary.Key;
                        Assert.Equal(new OperationalMetricProjectionSummary(projections[key]), detail.Summary);
                        Assert.Equal(expected[key].Document.SourceRevision, detail.Summary.SourceRevision);
                        Assert.Equal(expected[key].Payload, payloads[key]);
                        Assert.Equal(expected[key].Payload, OperationalMetricDependencySnapshotV2Codec.Encode(detail.Evidence));
                    }
                    return true;
                }, default);
            Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
        }
    }

    [Fact]
    public async Task RetainedOlderRowsAndLatestCheckpointKeepTheirIndependentHistoricalCuts()
    {
        var (first, next) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreatePublicationAdvanceEvidenceAsync();
        var prior = ContainmentArchiveBatch.Preflight(first); var proposed = ContainmentArchiveBatch.Preflight(next);
        var publisher = new SqlContainmentPublicationTransaction(fixture.ConnectionString);
        await publisher.PublishAsync(first, null, default);
        var expected = new OperationalMetricProjectionCheckpoint(prior.Processor, prior.Cut,
            new OperationalMetricProjectionBatchManifest(prior.Results.Select(r => r.Document.Key)));
        await publisher.PublishAsync(next, expected, default);
        foreach (var old in prior.Results)
        {
            var actual = await Reader.ReadDetailAsync(prior.Processor, old.Document.Key, default);
            Assert.NotNull(actual);
            Assert.Equal(old.Document.Key == proposed.Results[0].Document.Key ? proposed.Cut : prior.Cut, actual.SourceRevision);
        }
        var checkpoint = await new SqlServerOperationalMetricProjectionStore(fixture.ConnectionString).ReadCheckpointAsync(prior.Processor, prior.Cut.StreamId, default);
        Assert.NotNull(checkpoint); Assert.Equal(proposed.Cut, checkpoint.SourceRevision);
        Assert.Equal(proposed.Results[0].Document.Key, Assert.Single(checkpoint.BatchManifest.ProjectionKeys));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task MissingOrIncorrectProcessorPolicyNeverFallsBackToLegacy(bool policy)
    {
        var batch = await Publish();
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        await using var command = c.CreateCommand(); command.Parameters.AddWithValue("@Name", batch.Processor.Value);
        command.CommandText = "ALTER TABLE dbo.OperationalMetricProjectionProcessor NOCHECK CONSTRAINT CK_OMPP_FormatPolicy; " +
            (policy ? "UPDATE dbo.OperationalMetricProjectionProcessor SET EvaluationPolicyId=N'wrong-policy' WHERE ProcessorKey=@Name;" :
                "UPDATE dbo.OperationalMetricProjectionProcessor SET EvaluationPolicyId=NULL WHERE ProcessorKey=@Name;") +
            " ALTER TABLE dbo.OperationalMetricProjectionProcessor CHECK CONSTRAINT CK_OMPP_FormatPolicy;";
        // Foreign keys bind format numerically, so corrupt the policy only; both invalid policy shapes must reject.
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => Reader.ReadDetailAsync(batch.Processor, batch.Results[0].Document.Key, default).AsTask());
    }

    [Theory]
    [InlineData("manifest")] [InlineData("projection")] [InlineData("evidence")]
    [InlineData("dependency")][InlineData("archive")][InlineData("reference")][InlineData("witness")][InlineData("checkpoint")]
    public async Task CorruptionFailsClosedForBothDetailAndSummariesWithoutRepair(string kind)
    {
        var batch = await Publish(); var first = batch.Results[0].Document;
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        await using (var mutate = c.CreateCommand())
        {
            mutate.Parameters.AddWithValue("@Name", batch.Processor.Value);
            var processor = "(SELECT OperationalMetricProjectionProcessorRowId FROM dbo.OperationalMetricProjectionProcessor WHERE ProcessorKey=@Name)";
            var retained = " IN (SELECT OperationalMetricProjectionRowId FROM dbo.OperationalMetricProjection WHERE OperationalMetricProjectionProcessorRowId=" + processor + ")";
            mutate.CommandText = kind switch
            {
                "checkpoint" => "DELETE dbo.OperationalMetricProjectionCheckpoint WHERE OperationalMetricProjectionProcessorRowId=" + processor,
                "manifest" => "DELETE dbo.OperationalMetricProjectionManifest WHERE OperationalMetricProjectionProcessorRowId=" + processor,
                "projection" => "UPDATE dbo.OperationalMetricProjection SET Unit=N'corrupt' WHERE OperationalMetricProjectionProcessorRowId=" + processor,
                "evidence" => "DELETE dbo.OperationalMetricProjectionEvidence WHERE OperationalMetricProjectionRowId" + retained,
                "dependency" => "UPDATE dbo.OperationalMetricProjectionEvidence SET DependencySnapshotHash=0x0000000000000000000000000000000000000000000000000000000000000000 WHERE EvidenceKind=2 AND OperationalMetricProjectionRowId" + retained,
                "archive" => "DISABLE TRIGGER dbo.TR_OMPRA_Immutable ON dbo.OperationalMetricPublicationResultArchive; UPDATE dbo.OperationalMetricPublicationResultArchive SET ResultPayload=0x01 WHERE OperationalMetricProjectionProcessorRowId=" + processor + "; ENABLE TRIGGER dbo.TR_OMPRA_Immutable ON dbo.OperationalMetricPublicationResultArchive;",
                "reference" => "DISABLE TRIGGER dbo.TR_OMRWR_Immutable ON dbo.OperationalMetricResultWitnessReference; DELETE x FROM dbo.OperationalMetricResultWitnessReference x JOIN dbo.OperationalMetricPublicationResultArchive r ON r.ResultId=x.ResultId WHERE r.OperationalMetricProjectionProcessorRowId=" + processor + "; ENABLE TRIGGER dbo.TR_OMRWR_Immutable ON dbo.OperationalMetricResultWitnessReference;",
                _ => "DISABLE TRIGGER dbo.TR_OMCWA_Immutable ON dbo.OperationalMetricConflictWitnessArchive; UPDATE w SET WitnessPayload=0x01 FROM dbo.OperationalMetricConflictWitnessArchive w JOIN dbo.OperationalMetricProjectionProcessor p ON p.MetricAggregationProcessorRowId=w.MetricAggregationProcessorRowId WHERE p.OperationalMetricProjectionProcessorRowId=" + processor + "; ENABLE TRIGGER dbo.TR_OMCWA_Immutable ON dbo.OperationalMetricConflictWitnessArchive;"
            };
            await mutate.ExecuteNonQueryAsync();
        }
        var damaged = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => Reader.ReadDetailAsync(batch.Processor, first.Key, default).AsTask());
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => Reader.ReadPeriodSummariesAsync(batch.Processor, first.Key.MachineId, first.Key.PeriodId, first.Key.ContextKey, default).AsTask());
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => Reader.ReadPeriodsSummariesAsync(
            batch.Processor, first.Key.MachineId, [first.Key.PeriodId], first.Key.ContextKey, default).AsTask());
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => new SqlServerOperationalMetricProjectionStore(fixture.ConnectionString).ReadCheckpointAsync(batch.Processor, batch.Cut.StreamId, default).AsTask());
        Assert.Equal(damaged, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Fact]
    public async Task UnpublishedRegistrationIsEmptyButArchiveOnlyPreparationIsNotReportingAuthority()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        await using (var command = c.CreateCommand())
        {
            command.CommandText = """
                INSERT dbo.OperationalMetricProjectionProcessor
                (ProcessorKeyBinary,ProcessorKey,MetricAggregationProcessorRowId,MetricInputStreamRowId,PublicationFormatVersion,EvaluationPolicyId)
                SELECT @Key,@Name,MetricAggregationProcessorRowId,MetricInputStreamRowId,2,@Policy
                FROM dbo.MetricAggregationProcessor WHERE ProcessorKeyBinary=@AP;
                """;
            command.Parameters.Add("@Key", SqlDbType.VarBinary, StringOrderKeyV2Codec.MaximumEncodedLength).Value = StringOrderKeyV2Codec.Encode(batch.Processor.Value);
            command.Parameters.AddWithValue("@Name", batch.Processor.Value); command.Parameters.AddWithValue("@Policy", AvailabilityContainmentV1.PolicyId);
            command.Parameters.Add("@AP", SqlDbType.VarBinary, 512).Value = OrdinalStringKeyCodec.Encode(batch.Cut.ProcessorId.Value);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }
        Assert.Null(await Reader.ReadDetailAsync(batch.Processor, batch.Results[0].Document.Key, default));
        await using (var tx = c.BeginTransaction(IsolationLevel.Serializable))
        {
            _ = await SqlContainmentArchiveTransaction.PrepareAsync(c, tx, envelopes, false, default);
            await tx.CommitAsync();
        }
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => Reader.ReadDetailAsync(batch.Processor, batch.Results[0].Document.Key, default).AsTask());
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => new SqlServerOperationalMetricProjectionStore(fixture.ConnectionString).ReadCheckpointAsync(batch.Processor, batch.Cut.StreamId, default).AsTask());
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Theory]
    [InlineData("projection")]
    [InlineData("evidence")]
    public async Task CandidateRejectsSelectedPublicationDamageWithoutRepair(string kind)
    {
        var batch = await Publish();
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        await using (var command = c.CreateCommand())
        {
            command.Parameters.AddWithValue("@Name", batch.Processor.Value);
            command.CommandText = kind == "projection"
                ? "UPDATE p SET Unit=N'corrupt' FROM dbo.OperationalMetricProjection p JOIN dbo.OperationalMetricProjectionProcessor pp ON pp.OperationalMetricProjectionProcessorRowId=p.OperationalMetricProjectionProcessorRowId WHERE pp.ProcessorKey=@Name;"
                : "DELETE e FROM dbo.OperationalMetricProjectionEvidence e JOIN dbo.OperationalMetricProjection p ON p.OperationalMetricProjectionRowId=e.OperationalMetricProjectionRowId JOIN dbo.OperationalMetricProjectionProcessor pp ON pp.OperationalMetricProjectionProcessorRowId=p.OperationalMetricProjectionProcessorRowId WHERE pp.ProcessorKey=@Name;";
            Assert.True(await command.ExecuteNonQueryAsync() > 0);
        }
        var damaged = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(async () =>
        {
            await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
                (connection, transaction, token) => SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(
                    connection, transaction, batch.Processor, batch.Results.Select(r => r.Document.Key).ToArray(), token), default);
        });
        Assert.Equal(damaged, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));

        var publishedReader =
            new SqlServerAggregateOeePublishedEvidenceReader(
                fixture.ConnectionString);

        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(
            () => publishedReader.ReadAsync(
                batch.Processor,
                batch.Results.Select(r => r.Document.Key).ToArray(),
                default).AsTask());
    }

    [Fact]
    public async Task MissingHistoricalAuthorityIsDistinctFromCorruptedPublication()
    {
        var batch = await Publish(); var first = batch.Results[0].Document;
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        await using var command = c.CreateCommand();
        command.CommandText = "DELETE dbo.ProductionReferenceTimePublicationCut WHERE MetricAggregationProcessorRowId=(SELECT MetricAggregationProcessorRowId FROM dbo.MetricAggregationProcessor WHERE ProcessorKey=@AP);";
        command.Parameters.AddWithValue("@AP", batch.Cut.ProcessorId.Value); Assert.True(await command.ExecuteNonQueryAsync() > 0);
        await Assert.ThrowsAsync<MissingContainmentHistoricalAuthorityException>(() => Reader.ReadDetailAsync(batch.Processor, first.Key, default).AsTask());
        // Qualification only: selected canonical evidence does not establish historical authority.
        var damaged = await SqlContainmentPublicationIntegrationTests.Snapshot(c, null);
        var candidate = await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, batch.Processor,
            (connection, transaction, token) => SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(
                connection, transaction, batch.Processor, batch.Results.Select(r => r.Document.Key).ToArray(), token), default);
        Assert.Equal(batch.Results.Select(r => r.Document.Key).ToArray().Length, candidate.Count);
        foreach (var result in batch.Results)
            Assert.Equal(result.Payload.ToArray(), candidate[result.Document.Key]);
        Assert.Equal(damaged, await SqlContainmentPublicationIntegrationTests.Snapshot(c, null));
    }

    [Fact]
    public async Task ReadsUseCallerSerializableTransactionAndDoNotAcquireWriterGateOrMutateArchives()
    {
        var batch = await Publish();
        await using var c = fixture.CreateConnection(); await c.OpenAsync();
        await using (var unstable = c.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => SqlContainmentVerifiedRead.TryReadAsync(c, unstable, batch.Processor, default));
            await unstable.RollbackAsync();
        }
        await using var first = c.BeginTransaction(IsolationLevel.Serializable);
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(c, first);
        Assert.NotNull(await SqlContainmentVerifiedRead.TryReadAsync(c, first, batch.Processor, default));
        // A second reader must complete while the first still holds its transaction/gate/authority locks.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var detail = await Reader.ReadDetailAsync(batch.Processor, batch.Results[0].Document.Key, timeout.Token);
        Assert.NotNull(detail); Assert.Same(c, first.Connection);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(c, first));
        await first.RollbackAsync();
    }

    [Theory]
    [InlineData(-1, 0)] [InlineData(-1, 1)] [InlineData(-1, 2)]
    [InlineData(0, 0)] [InlineData(0, 1)] [InlineData(0, 2)]
    [InlineData(1, 0)] [InlineData(1, 1)] [InlineData(1, 2)]
    [InlineData(2, 0)] [InlineData(2, 1)] [InlineData(2, 2)]
    public async Task ReportingHttpQueryReturnsContainmentAndFailsClosedOnDamagedEvidence(int failure, int scope)
    {
        var day = scope == 1;
        var envelopes = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateVerifiedReadEvidenceAsync(day);
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes); var first = batch.Results[0].Document;
        if (scope == 2)
        {
            var shift = Assert.IsType<OperationalMetricPeriodId.Shift>(first.Key.PeriodId).ShiftOccurrenceId;
            var productionDay = new ProductionDayId(shift.SiteId, DateOnly.FromDateTime(shift.StartsAtUtc.UtcDateTime));
            var line = new ProductionLineId("p5-http-line");
            var roster = new MachineShiftOccurrenceRoster(first.Key.MachineId, line, productionDay,
                new MachineShiftOccurrenceRosterRevision(1), [new(first.Key.MachineId, line, shift, productionDay)]);
            await new SqlServerMachineShiftOccurrenceRosterStore(fixture.ConnectionString).CommitAsync(new(null, roster), default);
        }
        if (failure >= 0)
        {
            await using var c = fixture.CreateConnection(); await c.OpenAsync();
            await using var command = c.CreateCommand(); command.Parameters.AddWithValue("@Name", batch.Processor.Value);
            if (failure == 0)
                command.CommandText = "DELETE e FROM dbo.OperationalMetricProjectionEvidence e JOIN dbo.OperationalMetricProjection p ON p.OperationalMetricProjectionRowId=e.OperationalMetricProjectionRowId JOIN dbo.OperationalMetricProjectionProcessor pp ON pp.OperationalMetricProjectionProcessorRowId=p.OperationalMetricProjectionProcessorRowId WHERE pp.ProcessorKey=@Name;";
            else if (failure == 1)
            {
                var unsupported = batch.Results[0].Payload.ToArray(); unsupported[6] = 99;
                command.Parameters.Add("@Payload", SqlDbType.VarBinary, -1).Value = unsupported;
                command.Parameters.Add("@Result", SqlDbType.Binary, 32).Value = batch.Results[0].Id;
                command.CommandText = "DISABLE TRIGGER dbo.TR_OMPRA_Immutable ON dbo.OperationalMetricPublicationResultArchive; UPDATE dbo.OperationalMetricPublicationResultArchive SET ResultPayload=@Payload WHERE ResultId=@Result; ENABLE TRIGGER dbo.TR_OMPRA_Immutable ON dbo.OperationalMetricPublicationResultArchive;";
            }
            else
            {
                command.Parameters.AddWithValue("@AP", batch.Cut.ProcessorId.Value);
                command.CommandText = "DELETE dbo.ProductionReferenceTimePublicationCut WHERE MetricAggregationProcessorRowId=(SELECT MetricAggregationProcessorRowId FROM dbo.MetricAggregationProcessor WHERE ProcessorKey=@AP);";
            }
            await command.ExecuteNonQueryAsync();
        }
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IOperationalMetricReportingQueryProvider>(new SqlServerOperationalMetricReportingQueryProvider(fixture.ConnectionString));
        builder.Services.AddSingleton<IOperationalMetricProjectionQueryReader>(Reader);
        builder.Services.AddSingleton<IMachineShiftOccurrenceRosterStore>(new SqlServerMachineShiftOccurrenceRosterStore(fixture.ConnectionString));
        builder.Services.AddFactoryConnectOperationalMetricReporting();
        await using var app = builder.Build(); app.UseExceptionHandler(); app.MapOperationalMetricReportingEndpoints(); await app.StartAsync();
        HttpResponseMessage response;
        if (scope == 2)
        {
            var shift = Assert.IsType<OperationalMetricPeriodId.Shift>(first.Key.PeriodId).ShiftOccurrenceId;
            var request = new ProductionDayShiftOperationalMetricQueryRequest(
                [new(first.Key.MachineId.Value, batch.Processor.Value, shift.SiteId.Value, DateOnly.FromDateTime(shift.StartsAtUtc.UtcDateTime))],
                null, null, null, 100, null);
            response = await app.GetTestClient().PostAsJsonAsync("/api/reporting/v1/operational-metrics/production-day-shifts/query", request);
        }
        else if (day)
        {
            var period = Assert.IsType<OperationalMetricPeriodId.ProductionDay>(first.Key.PeriodId);
            var request = new ProductionDayOperationalMetricQueryRequest([new(first.Key.MachineId.Value, batch.Processor.Value)],
                period.ProductionDayId.BusinessDate, period.ProductionDayId.BusinessDate.AddDays(1), null, null, null, "period-ascending", 100, null);
            response = await app.GetTestClient().PostAsJsonAsync("/api/reporting/v1/operational-metrics/production-days/query", request);
        }
        else
        {
            var shift = Assert.IsType<OperationalMetricPeriodId.Shift>(first.Key.PeriodId);
            var request = new ShiftOperationalMetricQueryRequest([new(first.Key.MachineId.Value, batch.Processor.Value)],
                shift.ShiftOccurrenceId.StartsAtUtc, shift.ShiftOccurrenceId.EndsAtUtc, null, null, null, "period-ascending", 100, null);
            response = await app.GetTestClient().PostAsJsonAsync("/api/reporting/v1/operational-metrics/shifts/query", request);
        }
        if (failure >= 0)
        {
            Assert.Equal(failure switch { 1 => HttpStatusCode.NotImplemented, 2 => HttpStatusCode.ServiceUnavailable, _ => HttpStatusCode.InternalServerError }, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(failure switch { 1 => "unsupported-reporting-codec", 2 => "reporting-authority-unavailable", _ => "reporting-evidence-integrity" }, problem.RootElement.GetProperty("code").GetString());
            Assert.False(problem.RootElement.TryGetProperty("items", out _));
            return;
        }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = json.RootElement.GetProperty("items").EnumerateArray().ToArray();
        if (scope == 2)
        {
            Assert.Single(items); Assert.Equal(batch.Processor.Value, items[0].GetProperty("processorId").GetString());
            items = items[0].GetProperty("metrics").EnumerateArray().ToArray();
        }
        Assert.Equal(5, items.Length);
        foreach (var item in items)
        {
            var expected = batch.Results.Single(r => r.Document.Key.DefinitionId.MetricKey == item.GetProperty("metricKey").GetString());
            Assert.Equal(2, item.GetProperty("publicationFormatVersion").GetInt32());
            Assert.Equal(AvailabilityContainmentV1.PolicyId, item.GetProperty("evaluationPolicyId").GetString());
            Assert.Equal(Convert.ToHexString(expected.Id), item.GetProperty("resultId").GetString());
            Assert.Equal(expected.Document.Witness is null ? null : Convert.ToHexString(OperationalMetricContainmentIdentity.ComputeWitnessId(OperationalMetricConflictWitnessV1Codec.Encode(expected.Document.Witness))), item.GetProperty("conflictWitnessId").GetString());
        }
        var availability = items.Single(i => i.GetProperty("metricKey").GetString() == CanonicalMetricKeys.Availability);
        if (scope != 2) Assert.Equal(batch.Processor.Value, availability.GetProperty("processorId").GetString());
        Assert.Equal("unavailable", availability.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, availability.GetProperty("value").ValueKind);
        Assert.Equal("RunningOutsidePlannedProduction", availability.GetProperty("reasonCode").GetString());
    }
}
