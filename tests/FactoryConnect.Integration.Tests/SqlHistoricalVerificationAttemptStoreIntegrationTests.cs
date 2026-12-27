using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlHistoricalVerificationAttemptStoreIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    [Fact]
    public async Task MonitorRejectsInvalidWindowsAndHonorsCancellationBeforeConnecting()
    {
        var monitor = new SqlServerHistoricalVerificationMonitor("invalid");
        var start = DateTimeOffset.UnixEpoch;
        foreach (var end in new[] { start.AddTicks(-1), start, start.AddDays(1).AddTicks(1) })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => monitor.ReadAsync(start, end));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            monitor.ReadAsync(start, start.AddDays(1), new CancellationToken(true)));
    }

    [Fact]
    public async Task CompletedAttemptsAreExactIdempotentAndSticky()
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
            new(2, AvailabilityContainmentV1.PolicyId, digest, witness), "historical/1");
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var now = DateTimeOffset.UnixEpoch.AddTicks(1234567);
        HistoricalVerificationAttempt Attempt(HistoricalVerificationIdentity target, HistoricalVerificationOutcome outcome) =>
            new(Guid.NewGuid(), target, now, now.AddTicks(9), outcome);
        HistoricalVerificationIdentity Contract(string key) => new(identity.ProcessorId, identity.SourceCut, identity.Publication, key);

        Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));
        await store.RecordAsync(Attempt(identity, HistoricalVerificationOutcome.OperationalFailure));
        Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(identity));
        var verified = Attempt(identity, HistoricalVerificationOutcome.Verified);
        await Task.WhenAll(store.RecordAsync(verified), store.RecordAsync(verified));
        await store.RecordAsync(verified);
        Assert.Equal(1L, await CountAsync(verified.AttemptId));
        Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(identity));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RecordAsync(new(verified.AttemptId,
            identity, verified.StartedAt, verified.CompletedAt, HistoricalVerificationOutcome.Cancelled)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RecordAsync(new(verified.AttemptId,
            identity, verified.StartedAt, verified.CompletedAt.AddTicks(1), verified.Outcome)));
        foreach (var key in new[] { "historical/1 ", "Historical/1", "historical/1\0", "historical/1\ud800", "historical/1\ud801" })
        {
            var other = Contract(key);
            Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(other));
            await store.RecordAsync(Attempt(other, HistoricalVerificationOutcome.Verified));
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(other));
        }
        await store.RecordAsync(Attempt(identity, HistoricalVerificationOutcome.IntegrityDiscrepancy));
        await store.RecordAsync(Attempt(identity, HistoricalVerificationOutcome.Verified));
        Assert.Equal(HistoricalVerificationStatus.Invalid, await store.ReadStatusAsync(identity));
        Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(Contract("historical/1 ")));

        // The seven verified attempts include distinct contracts and a retry
        // after a discrepancy. The original identity must remain invalid.
        var monitor = new SqlServerHistoricalVerificationMonitor(fixture.ConnectionString);
        var completed = verified.CompletedAt;
        Assert.Empty(await monitor.ReadAsync(now, completed));
        var counts = await monitor.ReadAsync(completed, completed.AddTicks(1));
        Assert.Equal(3, counts.Count);
        Assert.Equal(new VerificationAttemptSummary(HistoricalVerificationOutcome.Verified, 7, completed), counts[0]);
        Assert.Equal(new VerificationAttemptSummary(HistoricalVerificationOutcome.IntegrityDiscrepancy, 1, completed), counts[1]);
        Assert.Equal(new VerificationAttemptSummary(HistoricalVerificationOutcome.OperationalFailure, 1, completed), counts[2]);
        Assert.Equal(HistoricalVerificationStatus.Invalid, await store.ReadStatusAsync(identity));

        var cut = identity.SourceCut;
        var wrongCut = new HistoricalVerificationIdentity(identity.ProcessorId,
            new(cut.ProcessorId, cut.StreamId, new MetricInputPosition(cut.Position.Value == 1 ? 2UL : 1UL)),
            identity.Publication, identity.VerificationContract);
        var wrongStream = new HistoricalVerificationIdentity(identity.ProcessorId,
            new(cut.ProcessorId, new MetricInputStreamId(cut.StreamId.MachineId, cut.StreamId.StreamKey + "-foreign"), cut.Position),
            identity.Publication, identity.VerificationContract);
        foreach (var wrong in new[] { wrongCut, wrongStream })
        {
            var rejected = Attempt(wrong, HistoricalVerificationOutcome.Verified);
            await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => store.RecordAsync(rejected));
            await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => store.ReadStatusAsync(wrong));
            Assert.Equal(0L, await CountAsync(rejected.AttemptId));
        }
        var missing = new HistoricalVerificationIdentity(identity.ProcessorId, cut,
            new(2, AvailabilityContainmentV1.PolicyId, new string('0', 64), null), identity.VerificationContract);
        var absent = Attempt(missing, HistoricalVerificationOutcome.Verified);
        await Assert.ThrowsAsync<MissingContainmentHistoricalAuthorityException>(() => store.RecordAsync(absent));
        Assert.Equal(0L, await CountAsync(absent.AttemptId));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var interrupted = Attempt(identity, HistoricalVerificationOutcome.Verified);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.RecordAsync(interrupted, cancelled.Token));
        Assert.Equal(0L, await CountAsync(interrupted.AttemptId));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ReadStatusAsync(Contract(new string('x', 257))));

        // Hold the exact attempt key in an uncommitted transaction.
        var recoveryIdentity = Contract("historical/recovery");
        var recovery = Attempt(recoveryIdentity, HistoricalVerificationOutcome.Verified);
        await using (var blocker = fixture.CreateConnection())
        {
            await blocker.OpenAsync();
            await using var transaction = (SqlTransaction)await blocker.BeginTransactionAsync(IsolationLevel.Serializable);
            await using var lockCommand = blocker.CreateCommand();
            lockCommand.Transaction = transaction;
            lockCommand.CommandText = "SELECT AttemptId FROM dbo.OperationalMetricVerificationAttempt WITH (UPDLOCK,HOLDLOCK) WHERE AttemptId=@id;";
            lockCommand.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = recovery.AttemptId;
            await lockCommand.ExecuteScalarAsync();
            using var cancellation = new CancellationTokenSource();
            var pending = store.RecordAsync(recovery, cancellation.Token);
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(750));
                Assert.False(pending.IsCompleted);
                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(15)));
            }
            finally
            {
                await cancellation.CancelAsync();
                await transaction.RollbackAsync();
            }
        }
        Assert.Equal(0L, await CountAsync(recovery.AttemptId));
        Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(recoveryIdentity));
        await store.RecordAsync(recovery);
        await store.RecordAsync(recovery);
        Assert.Equal(1L, await CountAsync(recovery.AttemptId));
        Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(recoveryIdentity));

        // Inject a SQL failure after INSERT, only for this test's attempt ID.
        var failureIdentity = Contract("historical/transaction-failure");
        var failure = Attempt(failureIdentity, HistoricalVerificationOutcome.Verified);
        await using (var connection = fixture.CreateConnection())
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                CREATE TRIGGER dbo.TR_OMVA_TestInsertFailure
                ON dbo.OperationalMetricVerificationAttempt AFTER INSERT
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM inserted WHERE AttemptId = '{failure.AttemptId:D}')
                        THROW 51022, 'Injected verification insert failure.', 1;
                END;
                """;
            await command.ExecuteNonQueryAsync();
            try
            {
                var error = await Assert.ThrowsAsync<SqlException>(() => store.RecordAsync(failure));
                Assert.Equal(51022, error.Number);
                Assert.Equal(0L, await CountAsync(failure.AttemptId));
                Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(failureIdentity));
            }
            finally
            {
                command.CommandText = "DROP TRIGGER dbo.TR_OMVA_TestInsertFailure;";
                await command.ExecuteNonQueryAsync();
            }
        }
        await store.RecordAsync(failure);
        Assert.Equal(1L, await CountAsync(failure.AttemptId));
        Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(failureIdentity));
    }

    private async Task<long> CountAsync(Guid attemptId)
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE AttemptId=@id;";
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = attemptId;
        return (long)(await command.ExecuteScalarAsync() ?? throw new InvalidOperationException("Missing count."));
    }
}
