using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Text.Json;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlHistoricalVerificationPerformanceIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true
    };

    [Fact]
    public async Task EligibleDiscoveryRejectsMissingStreamAuthority()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, token);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var contract = "historical/missing-authority-test/1";
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var now = DateTimeOffset.UtcNow;
        var before = await reader.ReadEligibleAsync(contract, 128, now, token);
        var target = before.First(x => x.ProcessorId == archive.Processor);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(token);
        var snapshot = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@id", SqlDbType.Binary, 32).Value = Convert.FromHexString(target.Publication.ResultId!);
        command.CommandText = "SELECT MetricInputStreamRowId FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@id;";
        var original = (long)(await command.ExecuteScalarAsync(token))!;
        command.Parameters.Add("@original", SqlDbType.BigInt).Value = original;
        try
        {
            command.CommandText = """
                SET XACT_ABORT ON;
                BEGIN TRANSACTION;
                ALTER TABLE dbo.OperationalMetricPublicationResultArchive NOCHECK CONSTRAINT FK_OMPRA_ProcessorSource;
                DISABLE TRIGGER dbo.TR_OMPRA_Immutable ON dbo.OperationalMetricPublicationResultArchive;
                UPDATE dbo.OperationalMetricPublicationResultArchive SET MetricInputStreamRowId=-1 WHERE ResultId=@id;
                ENABLE TRIGGER dbo.TR_OMPRA_Immutable ON dbo.OperationalMetricPublicationResultArchive;
                COMMIT;
                """;
            await command.ExecuteNonQueryAsync(token);
            await Assert.ThrowsAsync<MissingContainmentHistoricalAuthorityException>(() => reader.ReadEligibleAsync(contract, 128, now, token));
            await Assert.ThrowsAsync<MissingContainmentHistoricalAuthorityException>(() => reader.ReadPendingAsync(contract, 128, token));
        }
        finally
        {
            command.CommandText = """
                IF @@TRANCOUNT > 0 ROLLBACK;
                SET XACT_ABORT ON;
                BEGIN TRANSACTION;
                DISABLE TRIGGER dbo.TR_OMPRA_Immutable ON dbo.OperationalMetricPublicationResultArchive;
                UPDATE dbo.OperationalMetricPublicationResultArchive SET MetricInputStreamRowId=@original WHERE ResultId=@id;
                ENABLE TRIGGER dbo.TR_OMPRA_Immutable ON dbo.OperationalMetricPublicationResultArchive;
                ALTER TABLE dbo.OperationalMetricPublicationResultArchive WITH CHECK CHECK CONSTRAINT FK_OMPRA_ProcessorSource;
                COMMIT;
                """;
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }
        Assert.Equal(before.ToArray(), (await reader.ReadEligibleAsync(contract, 128, now, token)).ToArray());
        Assert.Equal(snapshot, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }

    [Fact]
    public async Task ConcurrentHistoricalVerificationAndAuthoritativeReporting()
    {
        var path = Environment.GetEnvironmentVariable("FC_VERIFICATION_CONCURRENT_PATH");
        if (string.IsNullOrWhiteSpace(path)) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var token = timeout.Token;
        var evidence = new SqlContainmentHistoricalResultIntegrationTests(fixture);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var arms = new List<object>();
        foreach (var concurrent in new[] { false, true })
        {
            var (envelopes, _) = await evidence.CreateArchiveTestEvidenceAsync();
            var publishClock = Stopwatch.StartNew();
            await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, token);
            publishClock.Stop();
            var archive = ContainmentArchiveBatch.Preflight(envelopes);
            var work = (await reader.ReadEligibleAsync(contract, 128, DateTimeOffset.UtcNow, token))
                .Where(x => x.ProcessorId == archive.Processor && x.SourceCut == archive.Cut).Take(2).ToArray();
            Assert.Equal(2, work.Length);
            await using var connection = fixture.CreateConnection();
            await connection.OpenAsync(token);
            var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
            using var reporting = new VerificationCommandCounter(fixture.ConnectionString);
            using var verification = new VerificationCommandCounter(fixture.ConnectionString);
            using var process = Process.GetCurrentProcess();
            async Task<OperationalMetricProjectionSummary[]> ReadAsync()
            {
                await using var c = new SqlConnection(reporting.ConnectionString);
                await c.OpenAsync(token);
                return await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(c, archive.Processor,
                    async (sql, transaction, ct) =>
                    {
                        var publication = await SqlContainmentVerifiedRead.TryReadAsync(sql, transaction, archive.Processor, ct);
                        Assert.NotNull(publication);
                        return publication.Projections.OrderBy(p => p.Key.ToString(), StringComparer.Ordinal)
                            .Select(p => new OperationalMetricProjectionSummary(p)).ToArray();
                    }, token);
            }
            var expected = await ReadAsync();
            Assert.NotEmpty(expected);
            var reportStart = reporting.Count;
            var reportSqlStart = reporting.Milliseconds;
            var latencies = new List<double>();
            async Task ReportAsync()
            {
                for (var i = 0; i < 10; i++)
                {
                    var clock = Stopwatch.StartNew();
                    var actual = await ReadAsync();
                    clock.Stop();
                    Assert.Equal(expected.Length, actual.Length);
                    Assert.Equal(expected, actual);
                    latencies.Add(clock.Elapsed.TotalMilliseconds);
                }
            }
            async Task<double> VerifyAsync()
            {
                var clock = Stopwatch.StartNew();
                var attempts = await new SqlServerHistoricalVerificationExecutor(verification.ConnectionString).ExecutePendingBatchAsync(work, token);
                clock.Stop();
                Assert.Equal(work, attempts.Select(x => x.Identity).ToArray());
                Assert.All(attempts, x => Assert.Equal(HistoricalVerificationOutcome.Verified, x.Outcome));
                return clock.Elapsed.TotalMilliseconds;
            }
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            var memory = process.WorkingSet64;
            double verifyMs;
            if (concurrent)
            {
                var reportTask = ReportAsync();
                var verifyTask = VerifyAsync();
                await Task.WhenAll(reportTask, verifyTask);
                verifyMs = await verifyTask;
            }
            else
            {
                await ReportAsync();
                verifyMs = await VerifyAsync();
            }
            process.Refresh();
            var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            var memoryAfter = process.WorkingSet64;
            Assert.Empty(reporting.Errors);
            Assert.Empty(verification.Errors);
            Assert.Equal(0, reporting.PendingCount);
            Assert.Equal(0, verification.PendingCount);
            var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
            foreach (var identity in work)
                Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity, token));
            Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
            arms.Add(new { concurrent, publishMs = publishClock.Elapsed.TotalMilliseconds, reportingMs = latencies,
                reportingCommands = reporting.Count - reportStart, reportingSqlMs = reporting.Milliseconds - reportSqlStart,
                verificationMs = verifyMs, verificationResults = work.Length, verificationCommands = verification.Count,
                verificationSqlMs = verification.Milliseconds, cpuMs, memoryBeforeBytes = memory, memoryAfterBytes = memoryAfter,
                publicationUnchanged = true });
        }
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { milestone = "FC-PERF-03E.5E.4A.1", arms }, ReportJsonOptions), token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationWaitsForActualHistoricalVerification(bool cancelVerification)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var (first, next) = await new SqlContainmentHistoricalResultIntegrationTests(fixture)
            .CreatePublicationAdvanceEvidenceAsync();
        var prior = ContainmentArchiveBatch.Preflight(first);
        var proposed = ContainmentArchiveBatch.Preflight(next);
        Assert.Equal(prior.Processor, proposed.Processor);
        Assert.True(proposed.Cut.Position.Value > prior.Cut.Position.Value);
        var publisher = new SqlContainmentPublicationTransaction(fixture.ConnectionString);
        await publisher.PublishAsync(first, null, token);
        var work = ExactVerificationWork(prior);
        await using var observer = fixture.CreateConnection();
        await observer.OpenAsync(token);
        await AssertExactPublicationAsync(prior, prior, token);
        await AssertAttemptCountsAsync(observer, work, 0, token);

        // This deliberately blocks the real verifier after its Shared processor gate.
        // It is a test-only lock on an isolated fixture, never a production SQL change.
        await using var blocker = fixture.CreateConnection();
        await blocker.OpenAsync(token);
        await using var transaction = (SqlTransaction)await blocker.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await using var command = blocker.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricResultWitnessReference WITH (TABLOCKX,HOLDLOCK);";
        _ = await command.ExecuteScalarAsync(token);
        var blockerId = blocker.ServerProcessId;
        var verifyConnection = QualificationConnection("verify");
        var publishConnection = QualificationConnection("publish");
        using var verifyCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var publishCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var executor = new SqlServerHistoricalVerificationExecutor(verifyConnection.ConnectionString);
        var verifyClock = Stopwatch.StartNew();
        var verifying = executor.ExecutePendingBatchAsync(work, verifyCancellation.Token);
        Task? publishing = null;
        var publishClock = new Stopwatch();
        var released = false;
        try
        {
            var verificationWait = await ObservePublicationBlockingAsync(observer, verifyConnection.ApplicationName,
                blockerId, false, verifying, token);
            publishClock.Start();
            publishing = new SqlContainmentPublicationTransaction(publishConnection.ConnectionString)
                .PublishAsync(next, CheckpointFor(prior), publishCancellation.Token);
            var publicationWait = await ObservePublicationBlockingAsync(observer, publishConnection.ApplicationName,
                verificationWait.SessionId, true, publishing, token);
            Assert.False(verifying.IsCompleted);
            Assert.False(publishing.IsCompleted);
            var observedPublishMs = publishClock.Elapsed.TotalMilliseconds;
            if (cancelVerification)
            {
                await verifyCancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                    await verifying.WaitAsync(TimeSpan.FromSeconds(10), token));
            }

            await transaction.RollbackAsync(token);
            released = true;
            var releaseMs = publishClock.Elapsed.TotalMilliseconds;
            await publishing;
            publishClock.Stop();
            if (!cancelVerification)
                AssertVerifiedAttempts(work, await verifying);
            verifyClock.Stop();

            // A cancelled verification must leave the old exact results pending even
            // though the publication has now advanced to a different source revision.
            await AssertAttemptCountsAsync(observer, work, cancelVerification ? 0 : 1, token);
            await AssertExactPublicationAsync(prior, proposed, token);
            var afterPublish = await SqlContainmentPublicationIntegrationTests.Snapshot(observer, null);
            var recoveryClock = Stopwatch.StartNew();
            if (cancelVerification)
                AssertVerifiedAttempts(work, await executor.ExecutePendingBatchAsync(work, token));
            var newWork = ExactVerificationWork(proposed);
            await AssertAttemptCountsAsync(observer, newWork, 0, token);
            AssertVerifiedAttempts(newWork, await executor.ExecutePendingBatchAsync(newWork, token));
            recoveryClock.Stop();
            await AssertVerifiedDurablyAsync(observer, executor, work, token);
            await AssertVerifiedDurablyAsync(observer, executor, newWork, token);
            await AssertExactPublicationAsync(prior, proposed, token);
            Assert.Equal(afterPublish, await SqlContainmentPublicationIntegrationTests.Snapshot(observer, null));
            await WritePublicationQualificationAsync(cancelVerification ? "cancel-recover" : "complete", new
            {
                milestone = "FC-PERF-03E.5E.4A.2", cancelVerification, verificationWait, publicationWait,
                observedPublishMs, releaseMs, publicationMs = publishClock.Elapsed.TotalMilliseconds,
                postReleasePublicationMs = publishClock.Elapsed.TotalMilliseconds - releaseMs,
                verificationAndPublicationMs = verifyClock.Elapsed.TotalMilliseconds,
                recoveryAndNewCutVerificationMs = recoveryClock.Elapsed.TotalMilliseconds,
                oldRevision = prior.Cut.Position.Value, newRevision = proposed.Cut.Position.Value,
                oldResults = work.Length, newResults = newWork.Length,
                exactHistoricalEvidenceUnchanged = true
            }, token);
        }
        finally
        {
            await verifyCancellation.CancelAsync();
            await publishCancellation.CancelAsync();
            if (!released) await transaction.RollbackAsync(CancellationToken.None);
            // Always drain both operations before the fixture can be disposed.
            await Record.ExceptionAsync(async () => await verifying.WaitAsync(TimeSpan.FromSeconds(20)));
            if (publishing is not null)
                await Record.ExceptionAsync(async () => await publishing.WaitAsync(TimeSpan.FromSeconds(20)));
        }
    }

    [Fact]
    public async Task PublicationAndVerificationProgressOnDifferentProcessorWhileGateIsHeld()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var evidence = new SqlContainmentHistoricalResultIntegrationTests(fixture);
        var (firstA, nextA) = await evidence.CreatePublicationAdvanceEvidenceAsync();
        var (firstB, nextB) = await evidence.CreatePublicationAdvanceEvidenceAsync();
        var priorA = ContainmentArchiveBatch.Preflight(firstA);
        var proposedA = ContainmentArchiveBatch.Preflight(nextA);
        var priorB = ContainmentArchiveBatch.Preflight(firstB);
        var proposedB = ContainmentArchiveBatch.Preflight(nextB);
        Assert.NotEqual(priorA.Processor, priorB.Processor);
        var publisher = new SqlContainmentPublicationTransaction(fixture.ConnectionString);
        await publisher.PublishAsync(firstA, null, token);
        await publisher.PublishAsync(firstB, null, token);
        var workA = ExactVerificationWork(priorA);
        var workB = ExactVerificationWork(priorB);
        await using var observer = fixture.CreateConnection();
        await observer.OpenAsync(token);
        await AssertAttemptCountsAsync(observer, workA, 0, token);
        await AssertAttemptCountsAsync(observer, workB, 0, token);

        // Isolate the gate from historical table locks: the same Shared gate used by
        // the verifier, held without data locks, while a real A publisher waits.
        await using var holder = fixture.CreateConnection();
        await holder.OpenAsync(token);
        await using var transaction = (SqlTransaction)await holder.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await SqlServerOperationalMetricProjectionProcessorGate.AcquireAsync(holder, transaction,
            priorA.Processor, OperationalMetricProjectionProcessorGateMode.Shared, token);
        var connectionA = QualificationConnection("publish-a");
        using var waitingCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var waitingClock = Stopwatch.StartNew();
        var waiting = new SqlContainmentPublicationTransaction(connectionA.ConnectionString)
            .PublishAsync(nextA, CheckpointFor(priorA), waitingCancellation.Token);
        var released = false;
        try
        {
            var waitA = await ObservePublicationBlockingAsync(observer, connectionA.ApplicationName,
                holder.ServerProcessId, true, waiting, token);
            // Bound this combined workload below the existing 15-second gate timeout.
            using var independent = CancellationTokenSource.CreateLinkedTokenSource(token);
            independent.CancelAfter(TimeSpan.FromSeconds(8));
            var independentClock = Stopwatch.StartNew();
            var publishBClock = Stopwatch.StartNew();
            await publisher.PublishAsync(nextB, CheckpointFor(priorB), independent.Token);
            publishBClock.Stop();
            var verifyBClock = Stopwatch.StartNew();
            var executorB = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
            AssertVerifiedAttempts(workB, await executorB.ExecutePendingBatchAsync(workB, independent.Token));
            var newB = ExactVerificationWork(proposedB);
            AssertVerifiedAttempts(newB, await executorB.ExecutePendingBatchAsync(newB, independent.Token));
            verifyBClock.Stop();
            independentClock.Stop();
            Assert.False(waiting.IsCompleted);
            var stillWaiting = await ObservePublicationBlockingAsync(observer, connectionA.ApplicationName,
                holder.ServerProcessId, true, waiting, independent.Token);
            await transaction.RollbackAsync(token);
            released = true;
            var releaseMs = waitingClock.Elapsed.TotalMilliseconds;
            await waiting;
            waitingClock.Stop();
            var afterPublish = await SqlContainmentPublicationIntegrationTests.Snapshot(observer, null);
            var executorA = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
            AssertVerifiedAttempts(workA, await executorA.ExecutePendingBatchAsync(workA, token));
            var newA = ExactVerificationWork(proposedA);
            AssertVerifiedAttempts(newA, await executorA.ExecutePendingBatchAsync(newA, token));
            await AssertVerifiedDurablyAsync(observer, executorA, workA, token);
            await AssertVerifiedDurablyAsync(observer, executorA, newA, token);
            await AssertVerifiedDurablyAsync(observer, executorB, workB, token);
            await AssertVerifiedDurablyAsync(observer, executorB, newB, token);
            await AssertExactPublicationAsync(priorA, proposedA, token);
            await AssertExactPublicationAsync(priorB, proposedB, token);
            Assert.Equal(afterPublish, await SqlContainmentPublicationIntegrationTests.Snapshot(observer, null));
            await WritePublicationQualificationAsync("independent", new
            {
                milestone = "FC-PERF-03E.5E.4A.2", waitA, stillWaiting,
                independentMs = independentClock.Elapsed.TotalMilliseconds,
                independentPublicationMs = publishBClock.Elapsed.TotalMilliseconds,
                independentVerificationMs = verifyBClock.Elapsed.TotalMilliseconds,
                blockedPublicationMs = waitingClock.Elapsed.TotalMilliseconds,
                postReleasePublicationMs = waitingClock.Elapsed.TotalMilliseconds - releaseMs,
                resultsA = workA.Length + newA.Length, resultsB = workB.Length + newB.Length,
                exactHistoricalEvidenceUnchanged = true
            }, token);
        }
        finally
        {
            await waitingCancellation.CancelAsync();
            if (!released) await transaction.RollbackAsync(CancellationToken.None);
            await Record.ExceptionAsync(async () => await waiting.WaitAsync(TimeSpan.FromSeconds(20)));
        }
    }

    private SqlConnectionStringBuilder QualificationConnection(string role) => new(fixture.ConnectionString)
    {
        ApplicationName = "FC-VerificationPublication:" + role + ":" + Guid.NewGuid().ToString("N"),
        Pooling = false
    };

    private sealed record PublicationBlockingEvidence(int SessionId, int BlockingSessionId,
        string WaitType, int WaitMs, string WaitResource, bool SharedGateBlocksWriter);

    private static async Task<PublicationBlockingEvidence> ObservePublicationBlockingAsync(SqlConnection observer,
        string application, int blockerId, bool requireGate, Task operation, CancellationToken token)
    {
        await using var command = observer.CreateCommand();
        command.CommandText = """
            SELECT CONVERT(int,r.session_id), CONVERT(int,r.blocking_session_id), r.wait_type,
                r.wait_time, r.wait_resource,
                CONVERT(bit,CASE WHEN EXISTS (
                    SELECT 1 FROM sys.dm_tran_locks w JOIN sys.dm_tran_locks h
                    ON h.resource_type=w.resource_type
                    AND h.resource_database_id=w.resource_database_id
                    AND h.resource_description=w.resource_description
                    WHERE w.request_session_id=r.session_id AND w.resource_type='APPLICATION'
                      AND w.request_mode='X' AND w.request_status='WAIT'
                      AND h.request_session_id=r.blocking_session_id AND h.request_mode='S'
                      AND h.request_status='GRANT'
                      AND w.request_owner_type='TRANSACTION' AND h.request_owner_type='TRANSACTION'
                ) THEN 1 ELSE 0 END)
            FROM sys.dm_exec_requests r JOIN sys.dm_exec_sessions s ON s.session_id=r.session_id
            WHERE s.program_name=@application AND r.blocking_session_id=@blocker
              AND r.wait_type LIKE 'LCK[_]M[_]%';
            """;
        command.Parameters.Add("@application", SqlDbType.NVarChar, 128).Value = application;
        command.Parameters.Add("@blocker", SqlDbType.Int).Value = blockerId;
        var clock = Stopwatch.StartNew();
        using var observation = CancellationTokenSource.CreateLinkedTokenSource(token);
        observation.CancelAfter(TimeSpan.FromSeconds(8));
        while (clock.Elapsed < TimeSpan.FromSeconds(7) && !operation.IsCompleted)
        {
            await using (var rows = await command.ExecuteReaderAsync(observation.Token))
            {
                while (await rows.ReadAsync(observation.Token))
                {
                    var gate = rows.GetBoolean(5);
                    if (!requireGate || gate)
                        return new(rows.GetInt32(0), rows.GetInt32(1), rows.GetString(2),
                            rows.GetInt32(3), rows.GetString(4), gate);
                }
            }
            await Task.Delay(50, observation.Token);
        }
        if (operation.IsFaulted) await operation;
        throw new InvalidOperationException("Expected actual SQL blocking session and lock mode were not observed for " + application);
    }

    private static OperationalMetricProjectionCheckpoint CheckpointFor(ContainmentArchiveBatch batch) =>
        new(batch.Processor, batch.Cut, new OperationalMetricProjectionBatchManifest(batch.Results.Select(r => r.Document.Key)));

    private static HistoricalVerificationIdentity[] ExactVerificationWork(ContainmentArchiveBatch batch) =>
        batch.Results.Select(result => new HistoricalVerificationIdentity(batch.Processor, batch.Cut,
            new OperationalMetricPublicationMetadata(2, AvailabilityContainmentV1.PolicyId,
                Convert.ToHexString(result.Id), result.Document.Witness is { } witness
                    ? Convert.ToHexString(OperationalMetricContainmentIdentity.ComputeWitnessId(
                        OperationalMetricConflictWitnessV1Codec.Encode(witness))) : null),
            SqlServerHistoricalVerificationExecutor.VerificationContract)).ToArray();

    private static void AssertVerifiedAttempts(HistoricalVerificationIdentity[] work,
        IReadOnlyList<HistoricalVerificationAttempt> attempts)
    {
        Assert.Equal(work, attempts.Select(x => x.Identity).ToArray());
        Assert.All(attempts, attempt => Assert.Equal(HistoricalVerificationOutcome.Verified, attempt.Outcome));
    }

    private static async Task AssertAttemptCountsAsync(SqlConnection connection, HistoricalVerificationIdentity[] work,
        long expected, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId=@id;";
        var id = command.Parameters.Add("@id", SqlDbType.Binary, 32);
        foreach (var identity in work)
        {
            id.Value = Convert.FromHexString(identity.Publication.ResultId!);
            Assert.Equal(expected, (long)(await command.ExecuteScalarAsync(token))!);
        }
    }

    private async Task AssertVerifiedDurablyAsync(SqlConnection connection, SqlServerHistoricalVerificationExecutor executor,
        HistoricalVerificationIdentity[] work, CancellationToken token)
    {
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        foreach (var identity in work)
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity, token));
        Assert.Empty(await executor.ExecutePendingBatchAsync(work, token));
        await AssertAttemptCountsAsync(connection, work, 1, token);
    }

    private async Task AssertExactPublicationAsync(ContainmentArchiveBatch prior, ContainmentArchiveBatch latest,
        CancellationToken token)
    {
        var expected = prior.Results.ToDictionary(r => r.Document.Key);
        foreach (var result in latest.Results) expected[result.Document.Key] = result;
        if (prior.Cut != latest.Cut)
        {
            Assert.Contains(expected.Values, r => r.Document.SourceRevision == prior.Cut);
            Assert.Contains(expected.Values, r => r.Document.SourceRevision == latest.Cut);
        }
        var checkpoint = await new SqlServerOperationalMetricProjectionStore(fixture.ConnectionString)
            .ReadCheckpointAsync(prior.Processor, prior.Cut.StreamId, token);
        Assert.NotNull(checkpoint);
        Assert.Equal(latest.Cut, checkpoint.SourceRevision);
        Assert.Equal(latest.Results.Select(r => r.Document.Key).OrderBy(k => k.ToString(), StringComparer.Ordinal),
            checkpoint.BatchManifest.ProjectionKeys.OrderBy(k => k.ToString(), StringComparer.Ordinal));
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(token);
        await SqlServerOperationalMetricProjectionStableRead.ExecuteAsync(connection, prior.Processor,
            async (sql, transaction, ct) =>
            {
                var authoritative = await SqlContainmentVerifiedRead.TryReadAsync(sql, transaction, prior.Processor, ct);
                Assert.NotNull(authoritative);
                var projections = authoritative.Projections.ToDictionary(p => p.Key);
                var payloads = await SqlContainmentVerifiedRead.ReadPublishedCandidatesAsync(sql, transaction,
                    prior.Processor, expected.Keys.ToArray(), ct);
                Assert.Equal(expected.Count, projections.Count);
                Assert.Equal(expected.Count, payloads.Count);
                foreach (var detail in SqlContainmentVerifiedRead.MaterializePublishedCandidateDetails(prior.Processor, payloads, ct))
                {
                    var key = detail.Summary.Key;
                    Assert.Equal(new OperationalMetricProjectionSummary(projections[key]), detail.Summary);
                    Assert.Equal(expected[key].Document.SourceRevision, detail.Summary.SourceRevision);
                    Assert.Equal(expected[key].Payload, payloads[key]);
                    Assert.Equal(expected[key].Payload, OperationalMetricDependencySnapshotV2Codec.Encode(detail.Evidence));
                }
                // Also check superseded archive payloads, not only retained projection keys.
                await using var command = sql.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "SELECT ResultPayload FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@id;";
                var id = command.Parameters.Add("@id", SqlDbType.Binary, 32);
                foreach (var result in prior.Results.Concat(latest.Results))
                {
                    id.Value = result.Id;
                    Assert.Equal(result.Payload, Assert.IsType<byte[]>(await command.ExecuteScalarAsync(ct)));
                }
                return true;
            }, token);
    }

    private static async Task WritePublicationQualificationAsync(string arm, object report, CancellationToken token)
    {
        var directory = Environment.GetEnvironmentVariable("FC_VERIFICATION_PUBLICATION_PATH");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, arm + ".json"),
            JsonSerializer.Serialize(report, ReportJsonOptions), token);
    }

    [Fact]
    public async Task FixedWorkloadIncrementalVerificationBaseline()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var evaluationTime = DateTimeOffset.UtcNow;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(token);
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        using var counter = new VerificationCommandCounter(fixture.ConnectionString);
        using var process = Process.GetCurrentProcess();
        var reader = new SqlServerHistoricalVerificationWorkReader(counter.ConnectionString);
        var executor = new SqlServerHistoricalVerificationExecutor(counter.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var discovery = new List<double>();
        HistoricalVerificationIdentity[] work = [];
        var discoveryStart = counter.Count;
        for (var i = 0; i < 6; i++)
        {
            var clock = Stopwatch.StartNew();
            var eligible = await reader.ReadEligibleAsync(contract, 128, evaluationTime, token);
            clock.Stop();
            var selected = eligible.Where(x => x.ProcessorId == archive.Processor && x.SourceCut == archive.Cut)
                .Take(2).ToArray();
            Assert.Equal(2, selected.Length);
            if (i == 0) work = selected;
            else
            {
                Assert.Equal(work, selected);
                discovery.Add(clock.Elapsed.TotalMilliseconds);
            }
        }
        var discoveryCommands = counter.Count - discoveryStart;
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId IN (@first,@second);";
        count.Parameters.Add("@first", SqlDbType.Binary, 32).Value = Convert.FromHexString(work[0].Publication.ResultId!);
        count.Parameters.Add("@second", SqlDbType.Binary, 32).Value = Convert.FromHexString(work[1].Publication.ResultId!);
        Assert.Equal(0L, (long)(await count.ExecuteScalarAsync(token))!);
        var commandStart = counter.Count;
        var sqlStart = counter.Milliseconds;
        process.Refresh();
        var cpuStart = process.TotalProcessorTime;
        var memoryStart = process.WorkingSet64;
        var timer = Stopwatch.StartNew();
        var attempts = await executor.ExecutePendingBatchAsync(work, token);
        timer.Stop();
        process.Refresh();
        var cpuMs = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
        var memoryEnd = process.WorkingSet64;
        var commands = counter.Count - commandStart;
        var sqlMs = counter.Milliseconds - sqlStart;
        Assert.Equal(work, attempts.Select(x => x.Identity).ToArray());
        Assert.All(attempts, x => Assert.Equal(HistoricalVerificationOutcome.Verified, x.Outcome));
        Assert.Equal(2L, (long)(await count.ExecuteScalarAsync(token))!);
        foreach (var identity in work)
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity, token));
        var restartTimer = Stopwatch.StartNew();
        Assert.Empty(await new SqlServerHistoricalVerificationExecutor(counter.ConnectionString).ExecutePendingBatchAsync(work, token));
        restartTimer.Stop();
        Assert.Equal(2L, (long)(await count.ExecuteScalarAsync(token))!);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
        Assert.Empty(counter.Errors);
        Assert.Equal(0, counter.PendingCount);
        Assert.True(commands > 0);
        Assert.True(discoveryCommands > 0);
        var sorted = discovery.OrderBy(x => x).ToArray();
        var report = new
        {
            milestone = "FC-PERF-03E.5E.1", workload = "synthetic-two-results-one-cut", evaluationTime,
            discoveryWarmupCalls = 1, discoveryMeasuredCalls = sorted.Length,
            discoveryMedianMs = sorted[2], discoveryMaxMs = sorted[^1], discoveryCommandsIncludingWarmup = discoveryCommands,
            batchResults = attempts.Count, batchElapsedMs = timer.Elapsed.TotalMilliseconds,
            resultsPerSecond = attempts.Count / timer.Elapsed.TotalSeconds,
            batchSqlCommands = commands, batchSqlClientExecuteMs = sqlMs,
            testProcessCpuMs = cpuMs, testProcessWorkingSetBeforeBytes = memoryStart,
            testProcessWorkingSetAfterBytes = memoryEnd, resolvedReplayMs = restartTimer.Elapsed.TotalMilliseconds,
            durableAttempts = 2, verified = 2, publicationUnchanged = true
        };
        var path = Environment.GetEnvironmentVariable("FC_VERIFICATION_BASELINE_PATH");
        if (!string.IsNullOrWhiteSpace(path))
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, ReportJsonOptions), token);
        Console.WriteLine(JsonSerializer.Serialize(report));
    }

    [Fact]
    public async Task FixedWorkloadIndividualVersusBatchVerification()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var evidence = new SqlContainmentHistoricalResultIntegrationTests(fixture);
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        async Task<HistoricalVerificationIdentity[]> PrepareAsync()
        {
            var (envelopes, _) = await evidence.CreateArchiveTestEvidenceAsync();
            await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, token);
            var archive = ContainmentArchiveBatch.Preflight(envelopes);
            var eligible = await reader.ReadEligibleAsync(contract, 128, DateTimeOffset.UtcNow, token);
            var work = eligible.Where(x => x.ProcessorId == archive.Processor && x.SourceCut == archive.Cut)
                .Take(2).ToArray();
            Assert.Equal(2, work.Length);
            return work;
        }

        var warmIndividual = await PrepareAsync();
        var warmBatch = await PrepareAsync();
        var individualWork = await PrepareAsync();
        var batchWork = await PrepareAsync();
        var all = warmIndividual.Concat(warmBatch).Concat(individualWork).Concat(batchWork).ToArray();
        Assert.Equal(8, all.Select(x => x.Publication.ResultId).Distinct(StringComparer.Ordinal).Count());
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(token);
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId=@id;";
        var id = count.Parameters.Add("@id", SqlDbType.Binary, 32);
        async Task<long> CountAsync(HistoricalVerificationIdentity identity)
        {
            id.Value = Convert.FromHexString(identity.Publication.ResultId!);
            return (long)(await count.ExecuteScalarAsync(token))!;
        }
        foreach (var identity in all)
            Assert.Equal(0L, await CountAsync(identity));

        async Task<(double ElapsedMs, int Commands, double SqlMs)> MeasureAsync(
            HistoricalVerificationIdentity[] work, bool batch)
        {
            using var counter = new VerificationCommandCounter(fixture.ConnectionString);
            var executor = new SqlServerHistoricalVerificationExecutor(counter.ConnectionString);
            var attempts = new List<HistoricalVerificationAttempt>();
            var timer = Stopwatch.StartNew();
            if (batch)
                attempts.AddRange(await executor.ExecutePendingBatchAsync(work, token));
            else
                foreach (var identity in work)
                    attempts.AddRange(await executor.ExecutePendingBatchAsync([identity], token));
            timer.Stop();
            Assert.Equal(work, attempts.Select(x => x.Identity).ToArray());
            Assert.All(attempts, x => Assert.Equal(HistoricalVerificationOutcome.Verified, x.Outcome));
            Assert.Empty(counter.Errors);
            Assert.Equal(0, counter.PendingCount);
            Assert.True(counter.Count > 0);
            Assert.True(timer.Elapsed.TotalMilliseconds > 0);
            foreach (var identity in work)
            {
                Assert.Equal(1L, await CountAsync(identity));
                Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity, token));
            }
            return (timer.Elapsed.TotalMilliseconds, counter.Count, counter.Milliseconds);
        }

        _ = await MeasureAsync(warmIndividual, false);
        _ = await MeasureAsync(warmBatch, true);
        var individual = await MeasureAsync(individualWork, false);
        var batch = await MeasureAsync(batchWork, true);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
        var report = new
        {
            milestone = "FC-PERF-03E.5E.2",
            workload = "synthetic-two-results-one-cut-per-arm",
            evaluationTime = DateTimeOffset.UtcNow,
            warmupResultsPerArm = 2, measuredResultsPerArm = 2,
            individual = new { elapsedMs = individual.ElapsedMs, sqlCommands = individual.Commands,
                sqlClientExecuteMs = individual.SqlMs, resultsPerSecond = 2000 / individual.ElapsedMs },
            batch = new { elapsedMs = batch.ElapsedMs, sqlCommands = batch.Commands,
                sqlClientExecuteMs = batch.SqlMs, resultsPerSecond = 2000 / batch.ElapsedMs },
            elapsedReductionPercent = 100 * (1 - batch.ElapsedMs / individual.ElapsedMs),
            commandReductionPercent = 100 * (1 - (double)batch.Commands / individual.Commands),
            speedup = individual.ElapsedMs / batch.ElapsedMs,
            measuredDurableAttempts = 4, warmupDurableAttempts = 4,
            measuredVerified = 4, publicationUnchanged = true
        };
        var path = Environment.GetEnvironmentVariable("FC_VERIFICATION_COMPARISON_PATH");
        if (!string.IsNullOrWhiteSpace(path))
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, ReportJsonOptions), token);
        Console.WriteLine(JsonSerializer.Serialize(report));
    }

    [Fact]
    public async Task GrowingVerifiedInventoryDiscoveryBaseline()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var token = timeout.Token;
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var evidence = new SqlContainmentHistoricalResultIntegrationTests(fixture);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(token);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricPublicationResultArchive;";
        async Task<long> InventoryAsync() => (long)(await count.ExecuteScalarAsync(token))!;

        async Task DrainAsync()
        {
            // Bound fixture work and fail rather than silently accepting unresolved evidence.
            for (var page = 0; page < 128; page++)
            {
                var pending = await reader.ReadPendingAsync(contract, 128, token);
                if (pending.Count == 0) return;
                foreach (var group in pending.GroupBy(x => (x.ProcessorId, x.SourceCut)))
                {
                    var work = group.ToArray();
                    var attempts = await executor.ExecutePendingBatchAsync(work, token);
                    Assert.Equal(work.Length, attempts.Count);
                    Assert.All(attempts, x => Assert.Equal(HistoricalVerificationOutcome.Verified, x.Outcome));
                }
            }
            throw new InvalidOperationException("Fixture drain exceeded bounded page count.");
        }

        await DrainAsync();
        var initialInventory = await InventoryAsync();
        var stages = new List<object>();
        var publications = 0;
        foreach (var target in new[] { 4, 8, 16 })
        {
            while (publications < target)
            {
                var (envelopes, _) = await evidence.CreateArchiveTestEvidenceAsync();
                await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, token);
                publications++;
                if (publications < target) await DrainAsync();
            }
            var expected = (await reader.ReadPendingAsync(contract, 128, token)).ToArray();
            Assert.NotEmpty(expected);
            Assert.True(expected.Length < 128);
            var inventory = await InventoryAsync();
            var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
            var now = DateTimeOffset.UtcNow;
            using var counter = new VerificationCommandCounter(fixture.ConnectionString);
            var measuredReader = new SqlServerHistoricalVerificationWorkReader(counter.ConnectionString);
            var samples = new List<object>();
            foreach (var limit in new[] { 1, 32, 128 })
            {
                var warm = (await measuredReader.ReadEligibleAsync(contract, limit, now, token)).ToArray();
                Assert.Equal(expected.Take(limit).ToArray(), warm);
                var startCommands = counter.Count;
                var startSql = counter.Milliseconds;
                var times = new List<double>();
                for (var sample = 0; sample < 10; sample++)
                {
                    var timer = Stopwatch.StartNew();
                    var actual = (await measuredReader.ReadEligibleAsync(contract, limit, now, token)).ToArray();
                    timer.Stop();
                    Assert.Equal(warm, actual);
                    times.Add(timer.Elapsed.TotalMilliseconds);
                }
                var sorted = times.OrderBy(x => x).ToArray();
                samples.Add(new { limit, returned = warm.Length, measuredCalls = sorted.Length,
                    medianMs = (sorted[4] + sorted[5]) / 2, maxMs = sorted[^1],
                    sqlCommands = counter.Count - startCommands, sqlClientExecuteMs = counter.Milliseconds - startSql });
            }
            await DrainAsync();
            var emptyTimer = Stopwatch.StartNew();
            var remaining = await measuredReader.ReadEligibleAsync(contract, 128, now, token);
            emptyTimer.Stop();
            Assert.Empty(remaining);
            Assert.Empty(counter.Errors);
            Assert.Equal(0, counter.PendingCount);
            Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
            stages.Add(new { publications, archiveResults = inventory, pendingBefore = expected.Length,
                pendingAfter = remaining.Count, emptyDiscoveryMs = emptyTimer.Elapsed.TotalMilliseconds, samples });
        }
        var report = new { milestone = "FC-PERF-03E.5E.3A", initialInventory, stages, publicationUnchanged = true };
        var path = Environment.GetEnvironmentVariable("FC_VERIFICATION_INVENTORY_PATH");
        if (!string.IsNullOrWhiteSpace(path))
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, ReportJsonOptions), token);
        Console.WriteLine(JsonSerializer.Serialize(report));
    }

    [Fact]
    public async Task LargerInventoryRetryDiscoveryBaseline()
    {
        // Opt-in: the ordinary regression suite must not build hundreds of archives.
        var path = Environment.GetEnvironmentVariable("FC_VERIFICATION_LARGE_INVENTORY_PATH");
        if (string.IsNullOrWhiteSpace(path)) return;
        var planDirectory = Environment.GetEnvironmentVariable("FC_VERIFICATION_PLAN_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(planDirectory)) Directory.CreateDirectory(planDirectory);
        var rewriteDirectory = Environment.GetEnvironmentVariable("FC_VERIFICATION_REWRITE_DIRECTORY");
        Assert.True(string.IsNullOrWhiteSpace(rewriteDirectory), "The rewrite is now the production reader; use FC_VERIFICATION_PLAN_DIRECTORY for qualification.");
        var indexDirectory = Environment.GetEnvironmentVariable("FC_VERIFICATION_INDEX_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(indexDirectory)) Directory.CreateDirectory(indexDirectory);
        var configured = Environment.GetEnvironmentVariable("FC_VERIFICATION_PUBLICATION_STAGES") ?? "50,125,250";
        var targets = configured.Split(',').Select(x => int.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.InRange(targets.Length, 1, 5);
        Assert.All(targets, x => Assert.InRange(x, 3, 500));
        Assert.Equal(targets.Distinct().OrderBy(x => x).ToArray(), targets);
        for (var i = 1; i < targets.Length; i++) Assert.True(targets[i] - targets[i - 1] >= 2);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        var token = timeout.Token;
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var evidence = new SqlContainmentHistoricalResultIntegrationTests(fixture);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(token);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricPublicationResultArchive;";
        async Task<long> InventoryAsync() => (long)(await count.ExecuteScalarAsync(token))!;
        async Task DrainAsync()
        {
            for (var page = 0; page < 128; page++)
            {
                var pending = await reader.ReadPendingAsync(contract, 128, token);
                if (pending.Count == 0) return;
                foreach (var group in pending.GroupBy(x => (x.ProcessorId, x.SourceCut)))
                {
                    var work = group.ToArray();
                    var attempts = await executor.ExecutePendingBatchAsync(work, token);
                    Assert.Equal(work.Length, attempts.Count);
                    Assert.All(attempts, x => Assert.Equal(HistoricalVerificationOutcome.Verified, x.Outcome));
                }
            }
            throw new InvalidOperationException("Fixture drain exceeded bounded page count.");
        }
        await DrainAsync();
        var initialInventory = await InventoryAsync();
        var publications = 0;
        var stages = new List<object>();
        foreach (var target in targets)
        {
            var setup = Stopwatch.StartNew();
            while (publications < target)
            {
                token.ThrowIfCancellationRequested();
                var (envelopes, _) = await evidence.CreateArchiveTestEvidenceAsync();
                await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, token);
                publications++;
                if (publications < target - 1) await DrainAsync();
            }
            var pending = (await reader.ReadPendingAsync(contract, 128, token)).ToArray();
            Assert.InRange(pending.Length, 4, 127);
            var now = DateTimeOffset.UtcNow;
            // Synthetic failure history only; successful outcomes must come from the executor.
            var deferred = pending[0];
            var retry = pending[1];
            await store.RecordAsync(new HistoricalVerificationAttempt(Guid.NewGuid(), deferred, now, now,
                HistoricalVerificationOutcome.OperationalFailure), token);
            var old = now.AddMinutes(-2);
            await store.RecordAsync(new HistoricalVerificationAttempt(Guid.NewGuid(), retry, old, old,
                HistoricalVerificationOutcome.OperationalFailure), token);
            var expected = pending.Skip(2).Append(retry).ToArray();
            var inventory = await InventoryAsync();
            var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
            setup.Stop();
            using var counter = new VerificationCommandCounter(fixture.ConnectionString);
            var measuredReader = new SqlServerHistoricalVerificationWorkReader(counter.ConnectionString);
            var samples = new List<object>();
            foreach (var limit in new[] { 1, 32, 128 })
            {
                var wanted = expected.Take(limit).ToArray();
                for (var i = 0; i < 2; i++)
                    Assert.Equal(wanted, (await measuredReader.ReadEligibleAsync(contract, limit, now, token)).ToArray());
                var startCommands = counter.Count;
                var startSql = counter.Milliseconds;
                var times = new List<double>();
                for (var i = 0; i < 30; i++)
                {
                    var timer = Stopwatch.StartNew();
                    var actual = (await measuredReader.ReadEligibleAsync(contract, limit, now, token)).ToArray();
                    timer.Stop();
                    Assert.Equal(wanted, actual);
                    times.Add(timer.Elapsed.TotalMilliseconds);
                }
                var sorted = times.OrderBy(x => x).ToArray();
                samples.Add(new { limit, returned = wanted.Length, measuredCalls = sorted.Length,
                    medianMs = (sorted[14] + sorted[15]) / 2, p95Ms = sorted[28], maxMs = sorted[^1],
                    sqlCommands = counter.Count - startCommands, sqlClientExecuteMs = counter.Milliseconds - startSql });
            }
            if (!string.IsNullOrWhiteSpace(planDirectory))
                await CaptureDiscoveryPlansAsync(planDirectory, inventory, "eligible", counter, measuredReader,
                    contract, now, expected, token);
            if (!string.IsNullOrWhiteSpace(indexDirectory))
                await CompareDiscoveryIndexesAsync(indexDirectory, inventory, "eligible", counter, measuredReader,
                    contract, now, expected, token, !string.IsNullOrWhiteSpace(rewriteDirectory));
            var boundary = await reader.ReadEligibleAsync(contract, 128, now.AddSeconds(60), token);
            Assert.Equal(expected.Append(deferred).ToArray(), boundary.ToArray());
            await DrainAsync();
            Assert.Empty(await reader.ReadEligibleAsync(contract, 128, now.AddSeconds(60), token));
            if (!string.IsNullOrWhiteSpace(planDirectory))
                await CaptureDiscoveryPlansAsync(planDirectory, inventory, "resolved", counter, measuredReader,
                    contract, now.AddSeconds(60), [], token);
            if (!string.IsNullOrWhiteSpace(indexDirectory))
                await CompareDiscoveryIndexesAsync(indexDirectory, inventory, "resolved", counter, measuredReader,
                    contract, now.AddSeconds(60), [], token, !string.IsNullOrWhiteSpace(rewriteDirectory));
            Assert.Empty(counter.Errors);
            Assert.Equal(0, counter.PendingCount);
            Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
            stages.Add(new { publications, archiveResults = inventory, setupMs = setup.Elapsed.TotalMilliseconds,
                neverAttempted = pending.Length - 2, deferredRetries = 1, eligibleRetries = 1,
                pendingAfter = 0, evaluationTime = now, samples });
        }
        var report = new { milestone = "FC-PERF-03E.6B.4", initialInventory, stages, publicationUnchanged = true };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, ReportJsonOptions), token);
        Console.WriteLine(JsonSerializer.Serialize(report));
    }

    private static async Task CompareDiscoveryIndexesAsync(string directory, long inventory, string phase,
        VerificationCommandCounter counter, SqlServerHistoricalVerificationWorkReader reader,
        string contract, DateTimeOffset evaluationTime, HistoricalVerificationIdentity[] expected,
        CancellationToken token, bool compareRewrite = false)
    {
        const string archive = """
            CREATE NONCLUSTERED INDEX IX_OMPRA_DiscoveryExperiment
            ON dbo.OperationalMetricPublicationResultArchive
                (OperationalMetricProjectionProcessorRowId, SourceRevisionPosition, ResultId)
            INCLUDE (MetricAggregationProcessorRowId, MetricInputStreamRowId,
                PublicationFormatVersion, EvaluationPolicyId, ConflictWitnessId);
            """;
        const string attempts = """
            CREATE NONCLUSTERED INDEX IX_OMVA_DiscoveryExperiment
            ON dbo.OperationalMetricVerificationAttempt
                (ResultId, VerificationContractKey, CompletedAtUtc DESC, AttemptId DESC)
            INCLUDE (Outcome);
            """;
        const string dropArchive = "DROP INDEX IX_OMPRA_DiscoveryExperiment ON dbo.OperationalMetricPublicationResultArchive;";
        const string dropAttempts = "DROP INDEX IX_OMVA_DiscoveryExperiment ON dbo.OperationalMetricVerificationAttempt;";
        // Only invoked by the disposable integration fixture, never an application database.
        await using var ddl = new SqlConnection(counter.ConnectionString);
        await ddl.OpenAsync(token);
        await using var command = ddl.CreateCommand();
        command.CommandTimeout = 60;
        async Task ExecuteAsync(string sql, CancellationToken cancellation)
        {
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellation);
        }
        command.CommandText = "SELECT COUNT(*) FROM sys.indexes WHERE name IN ('IX_OMPRA_DiscoveryExperiment','IX_OMVA_DiscoveryExperiment');";
        Assert.Equal(0, (int)(await command.ExecuteScalarAsync(token))!);
        async Task CaptureAsync(string configuration)
        {
            await CaptureDiscoveryPlansAsync(directory, inventory, phase + "-" + configuration, counter, reader,
                contract, evaluationTime, expected, token, measureLatency: compareRewrite);
            if (compareRewrite)
                await CaptureDiscoveryPlansAsync(directory, inventory, phase + "-" + configuration + "-rewrite",
                    counter, reader, contract, evaluationTime, expected, token, rewrite: true, measureLatency: true);
        }
        var archiveCreated = false;
        var attemptsCreated = false;
        try
        {
            await CaptureAsync("control");
            await ExecuteAsync(archive, token);
            archiveCreated = true;
            await CaptureAsync("archive");
            await ExecuteAsync(attempts, token);
            attemptsCreated = true;
            await CaptureAsync("both");
            await ExecuteAsync(dropArchive, token);
            archiveCreated = false;
            await CaptureAsync("attempts");
        }
        finally
        {
            // Cleanup is independent of the workload cancellation budget.
            try { if (archiveCreated) await ExecuteAsync(dropArchive, CancellationToken.None); }
            finally { if (attemptsCreated) await ExecuteAsync(dropAttempts, CancellationToken.None); }
        }
        await CaptureAsync("control-after");
    }

    private static async Task CaptureDiscoveryPlansAsync(string directory, long inventory, string phase,
        VerificationCommandCounter counter, SqlServerHistoricalVerificationWorkReader reader,
        string contract, DateTimeOffset evaluationTime, HistoricalVerificationIdentity[] expected,
        CancellationToken token, bool rewrite = false, bool measureLatency = false)
    {
        foreach (var limit in new[] { 1, 32, 128 })
        {
            // Capture the actual command and parameter metadata, not a handwritten SQL approximation.
            using var replay = new SqlCommand();
            var captures = 0;
            counter.Capture = command =>
            {
                captures++;
                replay.CommandText = command.CommandText;
                replay.CommandType = command.CommandType;
                replay.CommandTimeout = command.CommandTimeout;
                foreach (SqlParameter parameter in command.Parameters)
                    replay.Parameters.Add((SqlParameter)((ICloneable)parameter).Clone());
            };
            var wanted = expected.Take(limit).ToArray();
            try
            {
                Assert.Equal(wanted, (await reader.ReadEligibleAsync(contract, limit, evaluationTime, token)).ToArray());
            }
            finally { counter.Capture = null; }
            Assert.Equal(1, captures);
            Assert.Equal(CommandType.Text, replay.CommandType);
            if (rewrite) replay.CommandText = RewriteDiscoverySql(replay.CommandText);
            // A separate non-pooled session confines SET options to this diagnostic invocation.
            await using var connection = new SqlConnection(counter.ConnectionString);
            await connection.OpenAsync(token);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, token);
            replay.Connection = connection;
            replay.Transaction = transaction;
            var stem = FormattableString.Invariant($"{inventory}-{phase}-limit{limit}");
            if (measureLatency)
            {
                var timings = new List<double>();
                for (var iteration = 0; iteration < 12; iteration++)
                {
                    var start = Stopwatch.GetTimestamp();
                    await using (var sample = await replay.ExecuteReaderAsync(token))
                        await AssertDiscoveryRowsAsync(sample, wanted, token);
                    if (iteration >= 2) timings.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
                timings.Sort();
                await File.WriteAllTextAsync(Path.Combine(directory, stem + ".latency.json"),
                    JsonSerializer.Serialize(new { samples = timings, medianMs = (timings[4] + timings[5]) / 2,
                        maxMs = timings[^1] }, ReportJsonOptions), token);
            }
            var messages = new List<string>();
            connection.InfoMessage += (_, args) => messages.Add(args.Message);
            await using var settings = connection.CreateCommand();
            settings.Transaction = transaction;
            settings.CommandText = "SET STATISTICS IO ON; SET STATISTICS TIME ON; SET STATISTICS XML ON;";
            await settings.ExecuteNonQueryAsync(token);
            messages.Clear();
            replay.Connection = connection;
            replay.Transaction = transaction;
            var plans = new List<string>();
            await using (var results = await replay.ExecuteReaderAsync(token))
            {
                var dataSets = 0;
                do
                {
                    if (results.FieldCount == 9)
                    {
                        dataSets++;
                        await AssertDiscoveryRowsAsync(results, wanted, token);
                        continue;
                    }
                    Assert.Equal(1, results.FieldCount);
                    while (await results.ReadAsync(token))
                    {
                        var xml = results.GetValue(0) switch
                        {
                            string text => text,
                            System.Data.SqlTypes.SqlXml value => value.Value,
                            _ => throw new InvalidDataException("Unexpected showplan result type.")
                        };
                        var document = System.Xml.Linq.XDocument.Parse(xml);
                        Assert.Equal("ShowPlanXML", document.Root?.Name.LocalName);
                        plans.Add(xml);
                    }
                } while (await results.NextResultAsync(token));
                Assert.Equal(1, dataSets);
            }
            Assert.NotEmpty(plans);
            Assert.NotEmpty(messages);
            for (var index = 0; index < plans.Count; index++)
                await File.WriteAllTextAsync(Path.Combine(directory,
                    FormattableString.Invariant($"{stem}-{index + 1:D2}.sqlplan")), plans[index], token);
            await File.WriteAllLinesAsync(Path.Combine(directory, stem + ".statistics.txt"), messages, token);
            await transaction.RollbackAsync(token);
        }
    }

    private static string RewriteDiscoverySql(string control)
    {
        // Preserve the actual eligibility predicate and ordering verbatim. Fail closed on source drift.
        const string from = "FROM dbo.OperationalMetricPublicationResultArchive r";
        const string joins = "LEFT JOIN dbo.OperationalMetricProjectionProcessor p";
        const string apply = "OUTER APPLY";
        const string order = "ORDER BY CASE WHEN latest.Outcome IS NULL THEN 0 ELSE 1 END,";
        var fromAt = control.IndexOf(from, StringComparison.Ordinal);
        var joinsAt = control.IndexOf(joins, StringComparison.Ordinal);
        var applyAt = control.IndexOf(apply, StringComparison.Ordinal);
        var orderAt = control.IndexOf(order, StringComparison.Ordinal);
        Assert.True(fromAt > 0 && joinsAt > fromAt && applyAt > joinsAt && orderAt > applyAt);
        var predicate = control[applyAt..orderAt];
        var authority = control[joinsAt..applyAt];
        var ordering = control[orderAt..].Trim().TrimEnd(';');
        var outerOrdering = ordering.Replace("CASE WHEN latest.Outcome IS NULL THEN 0 ELSE 1 END", "r.RetryPriority", StringComparison.Ordinal)
            .Replace("latest.CompletedAtUtc", "r.RetryCompletedAtUtc", StringComparison.Ordinal);
        var projection = control[..fromAt].Replace("SELECT TOP (@limit)", "SELECT", StringComparison.Ordinal);
        return $"""
            ;WITH eligible AS (
                SELECT TOP (@limit) r.ResultId, r.OperationalMetricProjectionProcessorRowId,
                    r.SourceRevisionPosition, r.MetricAggregationProcessorRowId, r.MetricInputStreamRowId,
                    r.PublicationFormatVersion, r.EvaluationPolicyId, r.ConflictWitnessId,
                    CASE WHEN latest.Outcome IS NULL THEN 0 ELSE 1 END AS RetryPriority,
                    latest.CompletedAtUtc AS RetryCompletedAtUtc
                {from}
                {predicate}
                {ordering}
            )
            {projection} FROM eligible r
            {authority}
            {outerOrdering};
            """;
    }

    private static async Task AssertDiscoveryRowsAsync(SqlDataReader results,
        HistoricalVerificationIdentity[] wanted, CancellationToken token)
    {
        Assert.Equal(9, results.FieldCount);
        var index = 0;
        while (await results.ReadAsync(token))
        {
            Assert.True(index < wanted.Length);
            var identity = wanted[index++];
            Assert.Equal(identity.Publication.ResultId, Convert.ToHexString((byte[])results[0]));
            Assert.False(results.IsDBNull(1) || results.IsDBNull(2) || results.IsDBNull(3) || results.IsDBNull(4));
            Assert.Equal(identity.ProcessorId.Value, results.GetString(1));
            Assert.Equal(identity.SourceCut.ProcessorId.Value, results.GetString(2));
            Assert.Equal(identity.SourceCut.StreamId.MachineId.Value, results.GetGuid(3));
            Assert.Equal(identity.SourceCut.StreamId.StreamKey, results.GetString(4));
            Assert.Equal((decimal)identity.SourceCut.Position.Value, results.GetDecimal(5));
            Assert.Equal(identity.Publication.PublicationFormatVersion, results.GetInt16(6));
            Assert.Equal(identity.Publication.EvaluationPolicyId, results.GetString(7));
            Assert.Equal(identity.Publication.ConflictWitnessId, results.IsDBNull(8) ? null : Convert.ToHexString((byte[])results[8]));
        }
        Assert.Equal(wanted.Length, index);
    }

    private sealed class VerificationCommandCounter : IObserver<DiagnosticListener>,
        IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly string _application = "FC-VerificationBaseline:" + Guid.NewGuid().ToString("N");
        private readonly ConcurrentDictionary<SqlCommand, long> _pending = new();
        private readonly ConcurrentQueue<double> _completed = new();
        private readonly ConcurrentBag<IDisposable> _subscriptions = new();
        private readonly IDisposable _all;
        internal VerificationCommandCounter(string connectionString)
        {
            ConnectionString = new SqlConnectionStringBuilder(connectionString) { ApplicationName = _application, Pooling = false }.ConnectionString;
            _all = DiagnosticListener.AllListeners.Subscribe(this);
        }
        internal Action<SqlCommand>? Capture { get; set; }
        internal string ConnectionString { get; }
        internal int Count => _completed.Count;
        internal double Milliseconds => _completed.Sum();
        internal int PendingCount => _pending.Count;
        internal ConcurrentQueue<string> Errors { get; } = new();
        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == "SqlClientDiagnosticListener") _subscriptions.Add(value.Subscribe(this));
        }
        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Value?.GetType().GetProperty("Command")?.GetValue(value.Value) is not SqlCommand command) return;
            if (value.Key.EndsWith("WriteCommandBefore", StringComparison.Ordinal))
            {
                if (command.Connection is null || new SqlConnectionStringBuilder(command.Connection.ConnectionString).ApplicationName != _application) return;
                Capture?.Invoke(command);
                if (!_pending.TryAdd(command, Stopwatch.GetTimestamp())) Errors.Enqueue("Duplicate SQL start event.");
            }
            else if (value.Key.EndsWith("WriteCommandAfter", StringComparison.Ordinal) || value.Key.EndsWith("WriteCommandError", StringComparison.Ordinal))
            {
                if (_pending.TryRemove(command, out var started))
                {
                    _completed.Enqueue(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    if (value.Key.EndsWith("WriteCommandError", StringComparison.Ordinal)) Errors.Enqueue("SQL execution error.");
                }
            }
        }
        public void OnError(Exception error) => Errors.Enqueue(error.GetType().Name);
        public void OnCompleted() { }
        public void Dispose()
        {
            _all.Dispose();
            foreach (var subscription in _subscriptions) subscription.Dispose();
        }
    }
}
