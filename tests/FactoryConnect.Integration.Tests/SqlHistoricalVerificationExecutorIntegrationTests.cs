using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlHistoricalVerificationExecutorIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    [Fact]
    public async Task VerifiesExactArchivedResultAndRejectsForeignRequests()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        var result = batch.Results[0];
        var digest = Convert.ToHexString(result.Id);
        string? witness;
        await using (var connection = fixture.CreateConnection())
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT ConflictWitnessId FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@id;";
            command.Parameters.Add("@id", SqlDbType.Binary, 32).Value = result.Id;
            var value = await command.ExecuteScalarAsync();
            Assert.NotNull(value);
            witness = value is byte[] bytes ? Convert.ToHexString(bytes) : null;
        }
        var identity = new HistoricalVerificationIdentity(batch.Processor, batch.Cut,
            new(2, AvailabilityContainmentV1.PolicyId, digest, witness), SqlServerHistoricalVerificationExecutor.VerificationContract);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));
        var attempt = await executor.ExecuteAsync(identity);
        Assert.Equal(HistoricalVerificationOutcome.Verified, attempt.Outcome);
        Assert.Equal(identity, attempt.Identity);
        Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity));
        var cut = identity.SourceCut;
        var wrong = new HistoricalVerificationIdentity(identity.ProcessorId,
            new(cut.ProcessorId, cut.StreamId, new MetricInputPosition(cut.Position.Value == 1 ? 2UL : 1UL)),
            identity.Publication, identity.VerificationContract);
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => executor.ExecuteAsync(wrong));
        var missing = new HistoricalVerificationIdentity(identity.ProcessorId, cut,
            new(2, AvailabilityContainmentV1.PolicyId, new string('0', 64), null), identity.VerificationContract);
        await Assert.ThrowsAsync<MissingContainmentHistoricalAuthorityException>(() => executor.ExecuteAsync(missing));
        var unsupported = new HistoricalVerificationIdentity(identity.ProcessorId, cut, identity.Publication, "foreign/1");
        await Assert.ThrowsAsync<ArgumentException>(() => executor.ExecuteAsync(unsupported));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ExecuteAsync(identity, cancelled.Token));
        Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity));
    }

    [Fact]
    public async Task MissingWitnessReferencesAreStickyAndPersistenceFailureDoesNotSucceed()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        var result = batch.Results.First(r => r.References.Count > 0);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@id", SqlDbType.Binary, 32).Value = result.Id;
        command.CommandText = "SELECT ConflictWitnessId FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@id;";
        var value = await command.ExecuteScalarAsync();
        Assert.NotNull(value);
        var identity = new HistoricalVerificationIdentity(batch.Processor, batch.Cut,
            new(2, AvailabilityContainmentV1.PolicyId, Convert.ToHexString(result.Id),
                value is byte[] bytes ? Convert.ToHexString(bytes) : null),
            SqlServerHistoricalVerificationExecutor.VerificationContract);
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));

        // The fixture owns a disposable database. Scope the injected failure to this result.
        await using var triggerCommand = connection.CreateCommand();
        triggerCommand.CommandText = $"""
            CREATE TRIGGER dbo.TR_OMVA_ExecutorTestFailure
            ON dbo.OperationalMetricVerificationAttempt AFTER INSERT
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM inserted WHERE ResultId=0x{Convert.ToHexString(result.Id)})
                    THROW 51022, 'Injected executor persistence failure.', 1;
            END;
            """;
        await triggerCommand.ExecuteNonQueryAsync();
        try
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => executor.ExecuteAsync(identity));
            Assert.Equal(51022, error.Number);
            Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));
            command.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId=@id;";
            Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
        }
        finally
        {
            triggerCommand.CommandText = "DROP TRIGGER dbo.TR_OMVA_ExecutorTestFailure;";
            await triggerCommand.ExecuteNonQueryAsync();
        }
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));

        // Save the exact references in this session, then commit a test-only mutation.
        await using var saveCommand = connection.CreateCommand();
        saveCommand.CommandText = $"""
            SELECT ResultId, NodePath, WitnessId INTO #SavedExecutorReferences
            FROM dbo.OperationalMetricResultWitnessReference WHERE ResultId=0x{Convert.ToHexString(result.Id)};
            """;
        await saveCommand.ExecuteNonQueryAsync();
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
            var damaged = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
            var attempt = await executor.ExecuteAsync(identity);
            Assert.Equal(HistoricalVerificationOutcome.IntegrityDiscrepancy, attempt.Outcome);
            Assert.Equal(HistoricalVerificationStatus.Invalid, await store.ReadStatusAsync(identity));
            Assert.Equal(damaged, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
        }
        finally
        {
            command.CommandText = """
                IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
                INSERT dbo.OperationalMetricResultWitnessReference (ResultId, NodePath, WitnessId)
                SELECT s.ResultId, s.NodePath, s.WitnessId FROM #SavedExecutorReferences s
                WHERE NOT EXISTS (SELECT 1 FROM dbo.OperationalMetricResultWitnessReference r
                    WHERE r.ResultId=s.ResultId AND r.NodePath=s.NodePath);
                DROP TABLE #SavedExecutorReferences;
                """;
            await command.ExecuteNonQueryAsync();
        }
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
        var retry = await executor.ExecuteAsync(identity);
        Assert.Equal(HistoricalVerificationOutcome.Verified, retry.Outcome);
        Assert.Equal(HistoricalVerificationStatus.Invalid, await store.ReadStatusAsync(identity));
        command.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId=@id;";
        Assert.Equal(2L, (long)(await command.ExecuteScalarAsync())!);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BlockedWitnessReadRecordsNonIntegrityOutcomeAndAllowsRetry(bool cancel)
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        var result = batch.Results.First(r => r.References.Count > 0);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@id", SqlDbType.Binary, 32).Value = result.Id;
        command.CommandText = "SELECT ConflictWitnessId FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@id;";
        var value = await command.ExecuteScalarAsync();
        Assert.NotNull(value);
        var identity = new HistoricalVerificationIdentity(batch.Processor, batch.Cut,
            new(2, AvailabilityContainmentV1.PolicyId, Convert.ToHexString(result.Id),
                value is byte[] bytes ? Convert.ToHexString(bytes) : null),
            SqlServerHistoricalVerificationExecutor.VerificationContract);
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));
        HistoricalVerificationAttempt attempt;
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
            var pending = executor.ExecuteAsync(identity, cancellation.Token);
            try
            {
                // Observe a real server-side lock wait, not merely an unfinished Task.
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
                Assert.True(blocked, "Expected executor to reach a blocked witness-reference read.");
                if (cancel) await cancellation.CancelAsync();
                attempt = await pending.WaitAsync(TimeSpan.FromSeconds(60));
                Assert.Equal(cancel ? HistoricalVerificationOutcome.Cancelled : HistoricalVerificationOutcome.OperationalFailure,
                    attempt.Outcome);
            }
            finally
            {
                await cancellation.CancelAsync();
                await transaction.RollbackAsync();
                if (!pending.IsCompleted) await pending.WaitAsync(TimeSpan.FromSeconds(40));
            }
        }
        Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));
        command.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId=@id;";
        Assert.Equal(1L, (long)(await command.ExecuteScalarAsync())!);
        var retry = await executor.ExecuteAsync(identity);
        Assert.Equal(HistoricalVerificationOutcome.Verified, retry.Outcome);
        Assert.NotEqual(attempt.AttemptId, retry.AttemptId);
        Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity));
        Assert.Equal(2L, (long)(await command.ExecuteScalarAsync())!);
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }

    [Fact]
    public async Task CorruptedHistoricalContributionIsIsolatedAndRemainsInvalidAfterRepair()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var batch = ContainmentArchiveBatch.Preflight(envelopes);
        var result = batch.Results.First(r => r.References.Count > 0);
        var (otherEnvelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(otherEnvelopes, null, default);
        var otherBatch = ContainmentArchiveBatch.Preflight(otherEnvelopes);
        Assert.NotEqual(batch.Cut.StreamId, otherBatch.Cut.StreamId);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        async Task<HistoricalVerificationIdentity> IdentityAsync(ContainmentArchiveBatch archive, byte[] id)
        {
            await using var lookup = connection.CreateCommand();
            lookup.CommandText = "SELECT ConflictWitnessId FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@id;";
            lookup.Parameters.Add("@id", SqlDbType.Binary, 32).Value = id;
            var witness = await lookup.ExecuteScalarAsync();
            Assert.NotNull(witness);
            return new HistoricalVerificationIdentity(archive.Processor, archive.Cut,
                new(2, AvailabilityContainmentV1.PolicyId, Convert.ToHexString(id),
                    witness is byte[] bytes ? Convert.ToHexString(bytes) : null),
                SqlServerHistoricalVerificationExecutor.VerificationContract);
        }
        var identity = await IdentityAsync(batch, result.Id);
        var other = await IdentityAsync(otherBatch, otherBatch.Results[0].Id);
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@id", SqlDbType.Binary, 32).Value = result.Id;
        command.CommandText = """
            SELECT TOP (1) f.MetricInputFactRowId, f.MetricValue
            FROM dbo.OperationalMetricPublicationResultArchive r
            JOIN dbo.MetricAggregationContribution c
              ON c.MetricAggregationProcessorRowId=r.MetricAggregationProcessorRowId
             AND c.MetricInputStreamRowId=r.MetricInputStreamRowId
             AND c.Position<=r.SourceRevisionPosition
            JOIN dbo.MetricInputFact f ON f.MetricInputFactRowId=c.MetricInputFactRowId
            WHERE r.ResultId=@id AND f.MetricValue IS NOT NULL
            ORDER BY c.Position;
            """;
        long factId;
        string original;
        await using (var reader = await command.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            factId = reader.GetInt64(0);
            original = reader.GetString(1);
        }
        command.Parameters.Clear();
        command.Parameters.Add("@fact", SqlDbType.BigInt).Value = factId;
        command.Parameters.Add("@value", SqlDbType.NVarChar, -1).Value = "invalid-decimal";
        command.CommandText = "UPDATE dbo.MetricInputFact SET MetricValue=@value WHERE MetricInputFactRowId=@fact;";
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        try
        {
            Assert.Equal(HistoricalVerificationOutcome.IntegrityDiscrepancy, (await executor.ExecuteAsync(identity)).Outcome);
            Assert.Equal(HistoricalVerificationStatus.Invalid, await store.ReadStatusAsync(identity));
            Assert.Equal(HistoricalVerificationOutcome.Verified, (await executor.ExecuteAsync(other)).Outcome);
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(other));
        }
        finally
        {
            command.Parameters["@value"].Value = original;
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }
        Assert.Equal(HistoricalVerificationOutcome.Verified, (await executor.ExecuteAsync(identity)).Outcome);
        Assert.Equal(HistoricalVerificationStatus.Invalid, await store.ReadStatusAsync(identity));
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }
}
