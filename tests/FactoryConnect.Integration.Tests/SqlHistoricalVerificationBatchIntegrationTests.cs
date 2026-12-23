using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlHistoricalVerificationBatchIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    [Fact]
    public async Task ExactCutBatchPersistsIndividualOutcomes()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var work = (await reader.ReadPendingAsync(contract, 128)).GroupBy(x => x.SourceCut)
            .First(g => g.Count() > 1).Take(2).Reverse().ToArray();
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        await Assert.ThrowsAsync<ArgumentException>(() => executor.ExecuteBatchAsync([work[0], work[0]]));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ExecuteBatchAsync(work, cancelled.Token));
        var attempts = await executor.ExecuteBatchAsync(work);
        Assert.Equal(work, attempts.Select(x => x.Identity).ToArray());
        Assert.All(attempts, x => Assert.Equal(HistoricalVerificationOutcome.Verified, x.Outcome));
        foreach (var identity in work)
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity));
        var remaining = await reader.ReadPendingAsync(contract, 128);
        foreach (var identity in work)
            Assert.DoesNotContain(identity, remaining);
    }

    [Fact]
    public async Task MissingResultReferencesIsolateBatchFailureAndRemainInvalidAfterRepair()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var damagedId = Convert.ToHexString(archive.Results.First(r => r.References.Count > 0).Id);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var pending = await reader.ReadPendingAsync(contract, 128);
        var damaged = Assert.Single(pending, x => x.Publication.ResultId == damagedId);
        var healthy = pending.First(x => x.SourceCut == damaged.SourceCut && x.ProcessorId == damaged.ProcessorId &&
            x.Publication.ResultId != damagedId);
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@id", SqlDbType.Binary, 32).Value = Convert.FromHexString(damagedId);
        command.Parameters.Add("@healthy", SqlDbType.Binary, 32).Value = Convert.FromHexString(healthy.Publication.ResultId!);
        async Task<long> CountAsync()
        {
            command.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId IN (@id,@healthy);";
            return (long)(await command.ExecuteScalarAsync())!;
        }
        Assert.Equal(0L, await CountAsync());
        await using var save = connection.CreateCommand();
        save.CommandText = $"""
            SELECT ResultId, NodePath, WitnessId INTO #SavedBatchReferences
            FROM dbo.OperationalMetricResultWitnessReference WHERE ResultId=0x{damagedId};
            """;
        await save.ExecuteNonQueryAsync();
        try
        {
            command.CommandText = """
                SET XACT_ABORT ON;
                BEGIN TRANSACTION;
                DISABLE TRIGGER dbo.TR_OMRWR_Immutable ON dbo.OperationalMetricResultWitnessReference;
                DELETE dbo.OperationalMetricResultWitnessReference WHERE ResultId=@id;
                ENABLE TRIGGER dbo.TR_OMRWR_Immutable ON dbo.OperationalMetricResultWitnessReference;
                COMMIT TRANSACTION;
                """;
            await command.ExecuteNonQueryAsync();
            var mutated = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
            var attempts = await executor.ExecuteBatchAsync([healthy, damaged]);
            Assert.Equal(new[] { healthy, damaged }, attempts.Select(x => x.Identity).ToArray());
            Assert.Equal(HistoricalVerificationOutcome.Verified, attempts[0].Outcome);
            Assert.Equal(HistoricalVerificationOutcome.IntegrityDiscrepancy, attempts[1].Outcome);
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(healthy));
            Assert.Equal(HistoricalVerificationStatus.Invalid, await store.ReadStatusAsync(damaged));
            Assert.Equal(2L, await CountAsync());
            Assert.Equal(mutated, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
        }
        finally
        {
            command.CommandText = """
                IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
                INSERT dbo.OperationalMetricResultWitnessReference (ResultId, NodePath, WitnessId)
                SELECT s.ResultId, s.NodePath, s.WitnessId FROM #SavedBatchReferences s
                WHERE NOT EXISTS (SELECT 1 FROM dbo.OperationalMetricResultWitnessReference r
                    WHERE r.ResultId=s.ResultId AND r.NodePath=s.NodePath);
                DROP TABLE #SavedBatchReferences;
                """;
            await command.ExecuteNonQueryAsync();
        }
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
        Assert.Equal(HistoricalVerificationOutcome.Verified, (await executor.ExecuteAsync(damaged)).Outcome);
        Assert.Equal(HistoricalVerificationStatus.Invalid, await store.ReadStatusAsync(damaged));
        Assert.Equal(3L, await CountAsync());
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }

    [Fact]
    public async Task CancelledBlockedBatchReleasesGateAndPreservesPendingWork()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var work = (await reader.ReadPendingAsync(contract, 128))
            .Where(x => x.ProcessorId == archive.Processor && x.SourceCut == archive.Cut).Take(2).ToArray();
        Assert.Equal(2, work.Length);
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId IN (@first,@second);";
        count.Parameters.Add("@first", SqlDbType.Binary, 32).Value = Convert.FromHexString(work[0].Publication.ResultId!);
        count.Parameters.Add("@second", SqlDbType.Binary, 32).Value = Convert.FromHexString(work[1].Publication.ResultId!);
        Assert.Equal(0L, (long)(await count.ExecuteScalarAsync())!);
        await using (var blocker = fixture.CreateConnection())
        {
            await blocker.OpenAsync();
            await using var transaction = (SqlTransaction)await blocker.BeginTransactionAsync(IsolationLevel.Serializable);
            await using var lockCommand = blocker.CreateCommand();
            lockCommand.Transaction = transaction;
            lockCommand.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricResultWitnessReference WITH (TABLOCKX,HOLDLOCK);";
            Assert.True((long)(await lockCommand.ExecuteScalarAsync())! > 0);
            lockCommand.CommandText = "SELECT @@SPID;";
            var blockerId = Convert.ToInt32(await lockCommand.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            using var cancellation = new CancellationTokenSource();
            var pending = executor.ExecuteBatchAsync(work, cancellation.Token);
            try
            {
                await using var observe = connection.CreateCommand();
                observe.CommandText = "SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@blocker AND wait_type LIKE 'LCK_M_%';";
                observe.Parameters.Add("@blocker", SqlDbType.Int).Value = blockerId;
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                var blocked = false;
                while (elapsed.Elapsed < TimeSpan.FromSeconds(10) && !pending.IsCompleted)
                {
                    blocked = (long)(await observe.ExecuteScalarAsync())! > 0;
                    if (blocked) break;
                    await Task.Delay(100);
                }
                Assert.True(blocked, "Expected batch to reach a blocked witness-reference read.");
                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                    await pending.WaitAsync(TimeSpan.FromSeconds(20)));
                // Exclusive acquisition proves the cancelled shared transaction no longer owns the gate.
                await using var gateConnection = fixture.CreateConnection();
                await gateConnection.OpenAsync();
                await using var gateTransaction = (SqlTransaction)await gateConnection.BeginTransactionAsync(IsolationLevel.Serializable);
                using var gateTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await SqlServerOperationalMetricProjectionProcessorGate.AcquireAsync(gateConnection, gateTransaction,
                    archive.Processor, OperationalMetricProjectionProcessorGateMode.Exclusive, gateTimeout.Token);
                await gateTransaction.RollbackAsync();
            }
            finally
            {
                await cancellation.CancelAsync();
                await transaction.RollbackAsync();
                if (!pending.IsCompleted)
                {
                    try { await pending.WaitAsync(TimeSpan.FromSeconds(40)); }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                }
            }
        }
        Assert.Equal(0L, (long)(await count.ExecuteScalarAsync())!);
        var remaining = await reader.ReadPendingAsync(contract, 128);
        foreach (var identity in work)
        {
            Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));
            Assert.Contains(identity, remaining);
        }
        var attempts = await executor.ExecuteBatchAsync(work);
        Assert.Equal(work, attempts.Select(x => x.Identity).ToArray());
        Assert.All(attempts, x => Assert.Equal(HistoricalVerificationOutcome.Verified, x.Outcome));
        Assert.Equal(2L, (long)(await count.ExecuteScalarAsync())!);
        foreach (var identity in work)
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity));
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }

    [Fact]
    public async Task PartialBatchPersistenceResumesOnlyUnfinishedResults()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var work = (await new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString)
            .ReadPendingAsync(contract, 128))
            .Where(x => x.ProcessorId == archive.Processor && x.SourceCut == archive.Cut).Take(2).ToArray();
        Assert.Equal(2, work.Length);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId=@id;";
        count.Parameters.Add("@id", SqlDbType.Binary, 32);
        async Task<long> CountAsync(HistoricalVerificationIdentity identity)
        {
            count.Parameters["@id"].Value = Convert.FromHexString(identity.Publication.ResultId!);
            return (long)(await count.ExecuteScalarAsync())!;
        }
        foreach (var identity in work)
            Assert.Equal(0L, await CountAsync(identity));
        await using var trigger = connection.CreateCommand();
        trigger.CommandText = $"""
            CREATE TRIGGER dbo.TR_OMVA_BatchRecoveryTestFailure
            ON dbo.OperationalMetricVerificationAttempt AFTER INSERT
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM inserted WHERE ResultId=0x{work[1].Publication.ResultId})
                    THROW 51022, 'Injected batch persistence failure.', 1;
            END;
            """;
        await trigger.ExecuteNonQueryAsync();
        try
        {
            var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
            var error = await Assert.ThrowsAsync<SqlException>(() => executor.ExecuteBatchAsync(work));
            Assert.Equal(51022, error.Number);
            var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(work[0]));
            Assert.Equal(1L, await CountAsync(work[0]));
            foreach (var identity in work.Skip(1))
            {
                Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));
                Assert.Equal(0L, await CountAsync(identity));
            }
            Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
        }
        finally
        {
            trigger.CommandText = "DROP TRIGGER dbo.TR_OMVA_BatchRecoveryTestFailure;";
            await trigger.ExecuteNonQueryAsync();
        }
        var restartedReader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var pending = await restartedReader.ReadPendingAsync(contract, 128);
        Assert.DoesNotContain(work[0], pending);
        var resumed = pending.Where(x => work.Skip(1).Contains(x)).ToArray();
        Assert.Equal(work.Skip(1).ToArray(), resumed);
        var restartedExecutor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var attempts = await restartedExecutor.ExecuteBatchAsync(resumed);
        Assert.Equal(resumed, attempts.Select(x => x.Identity).ToArray());
        Assert.All(attempts, x => Assert.Equal(HistoricalVerificationOutcome.Verified, x.Outcome));
        var restartedStore = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var remaining = await restartedReader.ReadPendingAsync(contract, 128);
        foreach (var identity in work)
        {
            Assert.Equal(HistoricalVerificationStatus.Verified, await restartedStore.ReadStatusAsync(identity));
            Assert.Equal(1L, await CountAsync(identity));
            Assert.DoesNotContain(identity, remaining);
        }
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }

    [Fact]
    public async Task ConcurrentPendingWorkersSkipResolvedResultsAndAllowExplicitReverification()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var work = (await new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString)
            .ReadPendingAsync(contract, 128))
            .Where(x => x.ProcessorId == archive.Processor && x.SourceCut == archive.Cut).Take(2).ToArray();
        Assert.Equal(2, work.Length);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        var first = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var second = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var batches = await Task.WhenAll(first.ExecutePendingBatchAsync(work, timeout.Token),
            second.ExecutePendingBatchAsync(work.Reverse().ToArray(), timeout.Token));
        Assert.Single(batches, x => x.Count == 0);
        var attempts = Assert.Single(batches, x => x.Count == 2);
        Assert.All(attempts, x => Assert.Equal(HistoricalVerificationOutcome.Verified, x.Outcome));
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId=@id;";
        count.Parameters.Add("@id", SqlDbType.Binary, 32);
        foreach (var identity in work)
        {
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity));
            count.Parameters["@id"].Value = Convert.FromHexString(identity.Publication.ResultId!);
            Assert.Equal(1L, (long)(await count.ExecuteScalarAsync())!);
        }
        Assert.Empty(await second.ExecutePendingBatchAsync(work));
        Assert.Equal(HistoricalVerificationOutcome.Verified, (await first.ExecuteAsync(work[0])).Outcome);
        count.Parameters["@id"].Value = Convert.FromHexString(work[0].Publication.ResultId!);
        Assert.Equal(2L, (long)(await count.ExecuteScalarAsync())!);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }
    [Fact]
    public async Task RetryEligibilityDefersFailuresAndPrioritizesUnattemptedWork()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var work = (await reader.ReadPendingAsync(contract, 128))
            .Where(x => x.ProcessorId == archive.Processor && x.SourceCut == archive.Cut).Take(2).ToArray();
        Assert.Equal(2, work.Length);
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var cases = new (HistoricalVerificationOutcome Outcome, int Seconds)[]
        {
            (HistoricalVerificationOutcome.OperationalFailure, 60),
            (HistoricalVerificationOutcome.Cancelled, 30),
            (HistoricalVerificationOutcome.MissingHistoricalAuthority, 900),
            (HistoricalVerificationOutcome.UnsupportedCodec, 3600)
        };
        foreach (var item in cases)
        {
            now = now.AddHours(2);
            await store.RecordAsync(new HistoricalVerificationAttempt(Guid.NewGuid(), work[0], now, now, item.Outcome));
            var deferred = await reader.ReadEligibleAsync(contract, 128, now.AddSeconds(item.Seconds - 1));
            Assert.DoesNotContain(work[0], deferred);
            Assert.Contains(work[1], deferred);
            Assert.Contains(work[0], await reader.ReadPendingAsync(contract, 128));
            var eligible = (await reader.ReadEligibleAsync(contract, 128, now.AddSeconds(item.Seconds))).ToArray();
            Assert.Contains(work[0], eligible);
            Assert.Contains(work[1], eligible);
            Assert.True(Array.IndexOf(eligible, work[1]) < Array.IndexOf(eligible, work[0]));
            Assert.Equal(eligible.Take(1).ToArray(), (await reader.ReadEligibleAsync(contract, 1,
                now.AddSeconds(item.Seconds))).ToArray());
        }
        await store.RecordAsync(new HistoricalVerificationAttempt(Guid.NewGuid(), work[0], now, now,
            HistoricalVerificationOutcome.IntegrityDiscrepancy));
        await store.RecordAsync(new HistoricalVerificationAttempt(Guid.NewGuid(), work[1], now, now,
            HistoricalVerificationOutcome.Verified));
        var remaining = await reader.ReadEligibleAsync(contract, 128, now.AddDays(1));
        Assert.DoesNotContain(work[0], remaining);
        Assert.DoesNotContain(work[1], remaining);
        Assert.Equal(HistoricalVerificationStatus.Invalid, await store.ReadStatusAsync(work[0]));
        Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(work[1]));
    }

    [Fact]
    public async Task PendingOwnershipCancellationAndPersistenceFailureAllowRecovery()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var work = (await reader.ReadPendingAsync(contract, 128))
            .Where(x => x.ProcessorId == archive.Processor && x.SourceCut == archive.Cut).Take(2).ToArray();
        Assert.Equal(2, work.Length);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId IN (@first,@second);";
        count.Parameters.Add("@first", SqlDbType.Binary, 32).Value = Convert.FromHexString(work[0].Publication.ResultId!);
        count.Parameters.Add("@second", SqlDbType.Binary, 32).Value = Convert.FromHexString(work[1].Publication.ResultId!);
        async Task<long> CountAsync() => (long)(await count.ExecuteScalarAsync())!;
        Assert.Equal(0L, await CountAsync());
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        await using (var blocker = fixture.CreateConnection())
        {
            await blocker.OpenAsync();
            await using var ownership = (SqlTransaction)await blocker.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            await using var command = blocker.CreateCommand();
            command.Transaction = ownership;
            command.CommandText = "DECLARE @result int; EXEC @result = sys.sp_getapplock " +
                "@Resource=@resource, @LockMode='Exclusive', @LockOwner='Transaction', " +
                "@DbPrincipal='public', @LockTimeout=0; SELECT @result;";
            command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value =
                "FactoryConnect:HistoricalVerification:archive-result:1:" +
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    StringOrderKeyV2Codec.Encode(archive.Processor.Value)));
            Assert.True((int)(await command.ExecuteScalarAsync())! >= 0);
            command.CommandText = "SELECT @@SPID;";
            var blockerId = Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            using var cancellation = new CancellationTokenSource();
            var pending = executor.ExecutePendingBatchAsync(work, cancellation.Token);
            try
            {
                await using var observe = connection.CreateCommand();
                observe.CommandText = "SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@blocker AND wait_type LIKE 'LCK_M_%';";
                observe.Parameters.Add("@blocker", SqlDbType.Int).Value = blockerId;
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                var blocked = false;
                while (elapsed.Elapsed < TimeSpan.FromSeconds(10) && !pending.IsCompleted)
                {
                    blocked = (long)(await observe.ExecuteScalarAsync())! > 0;
                    if (blocked) break;
                    await Task.Delay(100);
                }
                Assert.True(blocked, "Expected incremental worker to wait for verification ownership.");
                Assert.Equal(0L, await CountAsync());
                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                    await pending.WaitAsync(TimeSpan.FromSeconds(20)));
            }
            finally
            {
                await cancellation.CancelAsync();
                await ownership.RollbackAsync();
                if (!pending.IsCompleted)
                {
                    try { await pending.WaitAsync(TimeSpan.FromSeconds(40)); }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                }
            }
        }
        Assert.Equal(0L, await CountAsync());
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        foreach (var identity in work)
            Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));
        await using var trigger = connection.CreateCommand();
        trigger.CommandText = $"""
            CREATE TRIGGER dbo.TR_OMVA_OwnershipRecoveryTestFailure
            ON dbo.OperationalMetricVerificationAttempt AFTER INSERT
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM inserted WHERE ResultId=0x{work[1].Publication.ResultId})
                    THROW 51022, 'Injected ownership persistence failure.', 1;
            END;
            """;
        await trigger.ExecuteNonQueryAsync();
        try
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => executor.ExecutePendingBatchAsync(work));
            Assert.Equal(51022, error.Number);
            Assert.Equal(1L, await CountAsync());
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(work[0]));
            Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(work[1]));
        }
        finally
        {
            trigger.CommandText = "DROP TRIGGER dbo.TR_OMVA_OwnershipRecoveryTestFailure;";
            await trigger.ExecuteNonQueryAsync();
        }
        var restarted = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var attempt = Assert.Single(await restarted.ExecutePendingBatchAsync(work));
        Assert.Equal(work[1], attempt.Identity);
        Assert.Equal(HistoricalVerificationOutcome.Verified, attempt.Outcome);
        Assert.Equal(2L, await CountAsync());
        Assert.Empty(await restarted.ExecutePendingBatchAsync(work));
        Assert.Equal(2L, await CountAsync());
        foreach (var identity in work)
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity));
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }
    [Fact]
    public async Task LostOwnershipSessionCannotPersistAndPendingWorkRecovers()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var work = (await reader.ReadPendingAsync(SqlServerHistoricalVerificationExecutor.VerificationContract, 128))
            .Where(x => x.ProcessorId == archive.Processor && x.SourceCut == archive.Cut).Take(2).ToArray();
        Assert.Equal(2, work.Length);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId IN (@first,@second);";
        count.Parameters.Add("@first", SqlDbType.Binary, 32).Value = Convert.FromHexString(work[0].Publication.ResultId!);
        count.Parameters.Add("@second", SqlDbType.Binary, 32).Value = Convert.FromHexString(work[1].Publication.ResultId!);
        async Task<long> CountAsync() => (long)(await count.ExecuteScalarAsync())!;
        Assert.Equal(0L, await CountAsync());
        await using var blocker = fixture.CreateConnection();
        await blocker.OpenAsync();
        await using var transaction = (SqlTransaction)await blocker.BeginTransactionAsync(IsolationLevel.Serializable);
        await using var lockCommand = blocker.CreateCommand();
        lockCommand.Transaction = transaction;
        lockCommand.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricResultWitnessReference WITH (TABLOCKX,HOLDLOCK);";
        Assert.True((long)(await lockCommand.ExecuteScalarAsync())! > 0);
        lockCommand.CommandText = "SELECT @@SPID;";
        var blockerId = Convert.ToInt32(await lockCommand.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        using var cancellation = new CancellationTokenSource();
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var pending = executor.ExecutePendingBatchAsync(work, cancellation.Token);
        var released = false;
        try
        {
            await using var observe = connection.CreateCommand();
            observe.CommandText = """
                SELECT DISTINCT l.request_session_id
                FROM sys.dm_tran_locks l
                WHERE l.resource_database_id=DB_ID() AND l.resource_type='APPLICATION'
                  AND l.request_owner_type='SESSION' AND l.request_mode='X' AND l.request_status='GRANT'
                  AND l.resource_description LIKE '%FactoryConnect:HistoricalVerifi%'
                  AND EXISTS (SELECT 1 FROM sys.dm_exec_requests r
                              WHERE r.database_id=DB_ID() AND r.blocking_session_id=@blocker
                                AND r.wait_type LIKE 'LCK_M_%');
                """;
            observe.Parameters.Add("@blocker", SqlDbType.Int).Value = blockerId;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            int? ownerId = null;
            while (elapsed.Elapsed < TimeSpan.FromSeconds(10) && !pending.IsCompleted)
            {
                await using var rows = await observe.ExecuteReaderAsync();
                if (await rows.ReadAsync())
                {
                    ownerId = Convert.ToInt32(rows.GetValue(0), System.Globalization.CultureInfo.InvariantCulture);
                    Assert.False(await rows.ReadAsync(), "Expected exactly one verification owner in the fixture database.");
                    break;
                }
                await Task.Delay(100);
            }
            Assert.NotNull(ownerId);
            Assert.NotEqual(blockerId, ownerId.Value);
            Assert.False(pending.IsCompleted);
            await using var kill = connection.CreateCommand();
            kill.CommandText = "KILL " + ownerId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await kill.ExecuteNonQueryAsync();
            await transaction.RollbackAsync();
            released = true;
            var failure = await Record.ExceptionAsync(async () => await pending.WaitAsync(TimeSpan.FromSeconds(40)));
            Assert.True(failure is SqlException or InvalidOperationException, $"Expected lost-session persistence failure, got {failure}.");
            Assert.Equal(0L, await CountAsync());
        }
        finally
        {
            await cancellation.CancelAsync();
            if (!released) await transaction.RollbackAsync();
            if (!pending.IsCompleted)
                await Record.ExceptionAsync(async () => await pending.WaitAsync(TimeSpan.FromSeconds(40)));
        }
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        foreach (var identity in work)
            Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));
        var restarted = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var recovered = await restarted.ExecutePendingBatchAsync(work);
        Assert.Equal(2, recovered.Count);
        Assert.All(recovered, attempt => Assert.Equal(HistoricalVerificationOutcome.Verified, attempt.Outcome));
        Assert.Equal(2L, await CountAsync());
        foreach (var identity in work)
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity));
        Assert.Empty(await restarted.ExecutePendingBatchAsync(work));
        Assert.Equal(2L, await CountAsync());
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }

    [Fact]
    public async Task PendingOwnershipIsIndependentAcrossProcessors()
    {
        var evidence = new SqlContainmentHistoricalResultIntegrationTests(fixture);
        var (firstEnvelopes, _) = await evidence.CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(firstEnvelopes, null, default);
        var (secondEnvelopes, _) = await evidence.CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(secondEnvelopes, null, default);
        var first = ContainmentArchiveBatch.Preflight(firstEnvelopes);
        var second = ContainmentArchiveBatch.Preflight(secondEnvelopes);
        Assert.NotEqual(first.Processor, second.Processor);
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var pending = await reader.ReadPendingAsync(SqlServerHistoricalVerificationExecutor.VerificationContract, 128);
        var a = Assert.Single(pending.Where(x => x.ProcessorId == first.Processor && x.SourceCut == first.Cut).Take(1));
        var b = Assert.Single(pending.Where(x => x.ProcessorId == second.Processor && x.SourceCut == second.Cut).Take(1));
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId=@id;";
        var id = count.Parameters.Add("@id", SqlDbType.Binary, 32);
        async Task<long> CountAsync(HistoricalVerificationIdentity identity)
        {
            id.Value = Convert.FromHexString(identity.Publication.ResultId!);
            return (long)(await count.ExecuteScalarAsync())!;
        }
        Assert.Equal(0L, await CountAsync(a));
        Assert.Equal(0L, await CountAsync(b));
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        await using var blocker = fixture.CreateConnection();
        await blocker.OpenAsync();
        await using var ownership = (SqlTransaction)await blocker.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await using var command = blocker.CreateCommand();
        command.Transaction = ownership;
        command.CommandText = "DECLARE @result int; EXEC @result = sys.sp_getapplock " +
            "@Resource=@resource, @LockMode='Exclusive', @LockOwner='Transaction', " +
            "@DbPrincipal='public', @LockTimeout=0; SELECT @result;";
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value =
            "FactoryConnect:HistoricalVerification:archive-result:1:" +
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                StringOrderKeyV2Codec.Encode(first.Processor.Value)));
        Assert.True((int)(await command.ExecuteScalarAsync())! >= 0);
        command.CommandText = "SELECT @@SPID;";
        var blockerId = Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        using var cancellation = new CancellationTokenSource();
        var waiting = executor.ExecutePendingBatchAsync([a], cancellation.Token);
        var released = false;
        try
        {
            await using var observe = connection.CreateCommand();
            observe.CommandText = "SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@blocker AND wait_type LIKE 'LCK_M_%';";
            observe.Parameters.Add("@blocker", SqlDbType.Int).Value = blockerId;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var blocked = false;
            while (elapsed.Elapsed < TimeSpan.FromSeconds(10) && !waiting.IsCompleted)
            {
                blocked = (long)(await observe.ExecuteScalarAsync())! > 0;
                if (blocked) break;
                await Task.Delay(100);
            }
            Assert.True(blocked, "Expected same-processor ownership contention.");
            // Cancel the waiting worker before its existing 15-second lock timeout.
            // Keep the external ownership lock held throughout processor B's execution.
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await waiting.WaitAsync(TimeSpan.FromSeconds(20)));
            using var otherCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var other = await new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString)
                .ExecutePendingBatchAsync([b], otherCancellation.Token);
            Assert.Equal(HistoricalVerificationOutcome.Verified, Assert.Single(other).Outcome);
            Assert.Equal(0L, await CountAsync(a));
            Assert.Equal(1L, await CountAsync(b));
            await ownership.RollbackAsync();
            released = true;
        }
        finally
        {
            await cancellation.CancelAsync();
            if (!released) await ownership.RollbackAsync();
            if (!waiting.IsCompleted)
                await Record.ExceptionAsync(async () => await waiting.WaitAsync(TimeSpan.FromSeconds(40)));
        }
        var recovered = await executor.ExecutePendingBatchAsync([a]);
        Assert.Equal(HistoricalVerificationOutcome.Verified, Assert.Single(recovered).Outcome);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(a));
        Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(b));
        Assert.Empty(await executor.ExecutePendingBatchAsync([a]));
        Assert.Empty(await executor.ExecutePendingBatchAsync([b]));
        Assert.Equal(1L, await CountAsync(a));
        Assert.Equal(1L, await CountAsync(b));
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }
}
