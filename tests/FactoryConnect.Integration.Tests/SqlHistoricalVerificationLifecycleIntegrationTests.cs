using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;
using State = FactoryConnect.Persistence.SqlServer.VerificationExecutionState;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlHistoricalVerificationLifecycleIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    private readonly SqlServerHistoricalVerificationLifecycle _store = new(fixture.ConnectionString);

    [Fact]
    public async Task ArchivedSubmissionResolvesExactIdentityAndSerializesConcurrentRetries()
    {
        var (seed, actor) = await SubmitAsync();
        var reader = new SqlServerHistoricalVerificationRequestReader(fixture.ConnectionString);
        var target = Assert.Single((await reader.ReadBatchAsync(seed, 0)).Batch.Identities);
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        var id = Guid.NewGuid();
        var machine = target.SourceCut.StreamId.MachineId.Value;
        var result = target.Publication.ResultId!;
        const HistoricalVerificationRequestMode mode = HistoricalVerificationRequestMode.Reverify;
        Task<bool> Submit() => store.SubmitArchivedResultAsync(id, actor, machine, result,
            target.VerificationContract, mode);
        var results = await Task.WhenAll(Submit(), Submit());
        Assert.Contains(true, results);
        Assert.Contains(false, results);
        var saved = (await reader.ReadBatchAsync(id, 0)).Batch;
        Assert.Equal(target, Assert.Single(saved.Identities));
        Assert.Equal(actor, saved.RequestedByUserId);
        Assert.Equal(mode, saved.Mode);
        Assert.False(await Submit());
        Assert.Equal(saved.RequestedAtUtc, (await reader.ReadBatchAsync(id, 0)).Batch.RequestedAtUtc);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitArchivedResultAsync(
            id, actor, machine, result, target.VerificationContract, HistoricalVerificationRequestMode.PendingOnly));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitArchivedResultAsync(
            id, Guid.NewGuid(), machine, result, target.VerificationContract, mode));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([
            new(id, actor, saved.RequestedAtUtc.AddSeconds(1), mode, [target])]));
        Assert.Equal(State.Queued, (await _store.ReadAsync(id)).State);
    }

    [Fact]
    public async Task CompletedArchivedSubmissionRetryPreservesTerminalProgressAndAttempt()
    {
        var (id, actor) = await SubmitAsync(HistoricalVerificationRequestMode.Reverify);
        var reader = new SqlServerHistoricalVerificationRequestReader(fixture.ConnectionString);
        var saved = (await reader.ReadBatchAsync(id, 0)).Batch;
        var target = Assert.Single(saved.Identities);
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        var runner = new SqlServerHistoricalVerificationRequestRunner(fixture.ConnectionString);
        var machine = target.SourceCut.StreamId.MachineId.Value;
        var result = target.Publication.ResultId!;
        const HistoricalVerificationRequestMode mode = HistoricalVerificationRequestMode.Reverify;
        var completed = new VerificationProgress(2, State.Completed, null);
        Assert.Equal(completed, await runner.RunAsync(id));

        async Task<Guid> ReadAttemptAsync()
        {
            await using var connection = fixture.CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
            command.CommandText = "SELECT AttemptId FROM dbo.HistoricalVerificationRequestAttempt WHERE RequestId=@id;";
            await using var rows = await command.ExecuteReaderAsync();
            Assert.True(await rows.ReadAsync());
            var attempt = rows.GetGuid(0);
            Assert.False(await rows.ReadAsync());
            return attempt;
        }

        var originalAttempt = await ReadAttemptAsync();
        Assert.False(await store.SubmitArchivedResultAsync(id, actor, machine, result,
            target.VerificationContract, mode));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitArchivedResultAsync(
            id, actor, machine, result, target.VerificationContract, HistoricalVerificationRequestMode.PendingOnly));
        var retried = (await reader.ReadBatchAsync(id, 0)).Batch;
        Assert.Equal(saved.RequestedAtUtc, retried.RequestedAtUtc);
        Assert.Equal(target, Assert.Single(retried.Identities));
        Assert.Equal(completed, await _store.ReadAsync(id));
        Assert.Equal(completed, await runner.RunAsync(id));
        Assert.Null(await _store.TryClaimAsync(id));
        Assert.Equal(originalAttempt, await ReadAttemptAsync());
        Assert.Equal(completed, await _store.ReadAsync(id));
    }

    [Fact]
    public async Task ArchivedSubmissionRejectsMismatchedOrMalformedScopeWithoutQueuing()
    {
        var (seed, actor) = await SubmitAsync();
        var reader = new SqlServerHistoricalVerificationRequestReader(fixture.ConnectionString);
        var target = Assert.Single((await reader.ReadBatchAsync(seed, 0)).Batch.Identities);
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        var id = Guid.NewGuid();
        var machine = target.SourceCut.StreamId.MachineId.Value;
        var result = target.Publication.ResultId!;
        Task<bool> Submit(Guid selected, string key, string contract) =>
            store.SubmitArchivedResultAsync(id, actor, selected, key, contract,
                HistoricalVerificationRequestMode.PendingOnly);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Submit(Guid.NewGuid(), result, target.VerificationContract));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Submit(machine, new string('0', 64), target.VerificationContract));
        await Assert.ThrowsAsync<ArgumentException>(() => Submit(machine, result, target.VerificationContract + " "));
        await Assert.ThrowsAsync<ArgumentException>(() => Submit(machine, result[..63], target.VerificationContract));
        await Assert.ThrowsAsync<ArgumentException>(() => Submit(machine, new string('X', 64), target.VerificationContract));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _store.ReadAsync(id));
    }

    [Fact]
    public async Task DiscoveryRotatesPastLiveOwnersAndIgnoresTerminalRequests()
    {
        var (first, _) = await SubmitAsync();
        var (second, _) = await SubmitAsync();
        var (terminal, actor) = await SubmitAsync();
        await _store.CancelAsync(terminal, actor);
        await using var owner = await _store.TryClaimAsync(first);
        Assert.NotNull(owner);
        var dispatcher = new SqlServerAdministratorVerificationDispatcher(fixture.ConnectionString);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            dispatcher.PollAsync(new CancellationToken(true)));
        var seen = new HashSet<Guid>();
        // Other tests sharing the fixture can leave interrupted requests. Discovery alone
        // must not claim any of them, even when the cursor wraps.
        for (var i = 0; i < 64; i++)
        {
            var candidate = await dispatcher.DiscoverAsync(default);
            if (candidate is Guid id) seen.Add(id);
        }
        Assert.Contains(first, seen);
        Assert.Contains(second, seen);
        Assert.DoesNotContain(terminal, seen);
        Assert.Equal(State.Queued, (await _store.ReadAsync(second)).State);
        Assert.Equal(new VerificationProgress(1, State.Running, null), await owner.ReadAsync());
    }

    [Fact]
    public async Task RunnerDoesNotStealOwnershipOrStartCancelledWork()
    {
        var runner = new SqlServerHistoricalVerificationRequestRunner(fixture.ConnectionString);
        var (id, actor) = await SubmitAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(id, new CancellationToken(true)));
        Assert.Equal(State.Queued, (await _store.ReadAsync(id)).State);
        await using (var owner = await _store.TryClaimAsync(id))
        {
            Assert.NotNull(owner);
            Assert.Equal(new VerificationProgress(1, State.Running, null), await runner.RunAsync(id));
            await _store.CancelAsync(id, actor);
        }
        await ConfirmOwnerReleasedAsync(id);
        var cancelled = new VerificationProgress(3, State.Cancelled, actor);
        Assert.Equal(cancelled, await runner.RunAsync(id));
        Assert.Equal(cancelled, await runner.RunAsync(id));
    }

    [Fact]
    public async Task RunnerFailsClosedForAmbiguousExplicitRecovery()
    {
        var (id, _) = await SubmitAsync(HistoricalVerificationRequestMode.Reverify);
        await using (var owner = await _store.TryClaimAsync(id))
        {
            Assert.NotNull(owner);
        }
        await ConfirmOwnerReleasedAsync(id);
        var runner = new SqlServerHistoricalVerificationRequestRunner(fixture.ConnectionString);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(id));
        Assert.Equal(new VerificationProgress(3, State.Failed, null), await runner.RunAsync(id));
    }

    [Fact]
    public async Task RunnerFinishesInterruptedExecutionWithoutReplayingLinkedAttempts()
    {
        var (id, _) = await SubmitAsync(HistoricalVerificationRequestMode.Reverify);
        await using (var owner = await _store.TryClaimAsync(id))
        {
            Assert.NotNull(owner);
            Assert.Single((await owner.ExecuteNextBatchAsync()).Attempts);
        }
        await ConfirmOwnerReleasedAsync(id);
        var runner = new SqlServerHistoricalVerificationRequestRunner(fixture.ConnectionString);
        Assert.Equal(new VerificationProgress(3, State.Completed, null), await runner.RunAsync(id));
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        command.CommandText = "SELECT COUNT(*) FROM dbo.HistoricalVerificationRequestAttempt WHERE RequestId=@id;";
        Assert.Equal(1, (int)(await command.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task InterruptedExplicitExecutionCannotSilentlyReplayAttempts()
    {
        var (id, _) = await SubmitAsync(HistoricalVerificationRequestMode.Reverify);
        await using (var owner = await _store.TryClaimAsync(id))
        {
            Assert.NotNull(owner);
            Assert.Single((await owner.ExecuteNextBatchAsync()).Attempts);
        }
        await ConfirmOwnerReleasedAsync(id);
        await using var recovered = await _store.TryClaimAsync(id);
        Assert.NotNull(recovered);
        var replay = await recovered.ExecuteNextBatchAsync();
        Assert.Empty(replay.Attempts);
        Assert.Null(replay.Selection.NextTargetOrdinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => recovered.ExecuteNextBatchAsync());
        Assert.Equal(State.Completed, (await recovered.CompleteAsync()).State);
    }

    [Fact]
    public async Task UnlinkedExplicitHistoryStillRequiresInvestigation()
    {
        var (id, _) = await SubmitAsync(HistoricalVerificationRequestMode.Reverify);
        await using (var owner = await _store.TryClaimAsync(id))
        {
            Assert.NotNull(owner);
        }
        await ConfirmOwnerReleasedAsync(id);
        await using var recovered = await _store.TryClaimAsync(id);
        Assert.NotNull(recovered);
        await Assert.ThrowsAsync<InvalidOperationException>(() => recovered.ExecuteNextBatchAsync());
        Assert.Equal(State.Running, (await recovered.ReadAsync()).State);
    }

    [Fact]
    public async Task QueuedCancellationIsAttributedImmutableAndTerminal()
    {
        var (id, actor) = await SubmitAsync();
        Assert.Equal(State.Queued, (await _store.ReadAsync(id)).State);
        await Assert.ThrowsAsync<ArgumentException>(() => _store.CancelAsync(id, Guid.Empty));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _store.CancelAsync(Guid.NewGuid(), actor));
        var cancelled = await _store.CancelAsync(id, actor);
        Assert.Equal(new VerificationProgress(1, State.Cancelled, actor), cancelled);
        Assert.Equal(cancelled, await _store.CancelAsync(id, actor));
        Assert.Null(await _store.TryClaimAsync(id));
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        command.CommandText = "DELETE dbo.HistoricalVerificationLifecycle WHERE RequestId=@id;";
        Assert.Equal(51024, (await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync())).Number);
        Assert.Equal(cancelled, await _store.ReadAsync(id));
    }

    [Fact]
    public async Task ExactlyOneSessionOwnsWorkAndLostOwnerCannotFinalize()
    {
        var (id, actor) = await SubmitAsync();
        var contenders = await Task.WhenAll(_store.TryClaimAsync(id), _store.TryClaimAsync(id));
        var old = Assert.Single(contenders.OfType<SqlServerHistoricalVerificationLifecycle.Ownership>());
        await using (old)
        {
            Assert.Equal(new VerificationProgress(1, State.Running, null), await old.ReadAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => old.AcknowledgeCancellationAsync());
            Assert.Null(await _store.TryClaimAsync(id));
        }
        await ConfirmOwnerReleasedAsync(id);
        await using var recovered = await _store.TryClaimAsync(id);
        Assert.NotNull(recovered);
        Assert.Equal(new VerificationProgress(2, State.Running, null), await recovered.ReadAsync());
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => old.CompleteAsync());
        var completed = await recovered.CompleteAsync();
        Assert.Equal(new VerificationProgress(3, State.Completed, null), completed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => recovered.FailAsync());
        Assert.Equal(completed, await _store.CancelAsync(id, actor));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecordedCancellationWinsEvenWhenSessionIsInterrupted(bool interrupt)
    {
        var (id, actor) = await SubmitAsync();
        await using (var owner = await _store.TryClaimAsync(id))
        {
            Assert.NotNull(owner);
            var pending = await _store.CancelAsync(id, actor);
            Assert.Equal(new VerificationProgress(2, State.CancellationRequested, actor), pending);
            Assert.Equal(pending, await owner.ReadAsync());
            Assert.Equal(pending, await _store.CancelAsync(id, actor));
            Assert.Null(await _store.TryClaimAsync(id));
            if (!interrupt) Assert.Equal(State.Cancelled, (await owner.CompleteAsync()).State);
        }
        await ConfirmOwnerReleasedAsync(id);
        Assert.Null(await _store.TryClaimAsync(id));
        Assert.Equal(new VerificationProgress(3, State.Cancelled, actor), await _store.ReadAsync(id));
    }

    [Fact]
    public async Task FailureIsTerminalAndDoesNotRecordAnEvidenceOutcome()
    {
        var (id, _) = await SubmitAsync();
        await using (var owner = await _store.TryClaimAsync(id))
        {
            Assert.NotNull(owner);
            Assert.Equal(State.Failed, (await owner.FailAsync()).State);
        }
        Assert.Null(await _store.TryClaimAsync(id));
        Assert.Equal(State.Failed, (await _store.ReadAsync(id)).State);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        command.CommandText = """
            SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt a
            JOIN dbo.HistoricalVerificationTarget t ON a.ResultId=t.ResultId WHERE t.RequestId=@id;
            """;
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
    }

    // Client disposal can precede SQL Server releasing the session lock. Synchronize
    // without polling TryClaimAsync, which itself changes durable lifecycle state.
    private async Task ConfirmOwnerReleasedAsync(Guid id)
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @rc int;
            EXEC @rc=sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=5000, @DbPrincipal='public';
            SELECT @rc;
            """;
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value =
            $"FactoryConnect:VerificationRequest:{id:N}";
        var result = (int)(await command.ExecuteScalarAsync())!;
        await transaction.RollbackAsync();
        Assert.True(result is 0 or 1, $"SQL Server did not release the prior request lock (result {result}).");
    }

    internal async Task<(Guid Id, Guid Actor)> SubmitAsync(
        HistoricalVerificationRequestMode mode = HistoricalVerificationRequestMode.PendingOnly)
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture)
            .CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var id = Guid.NewGuid();
        var actor = Guid.NewGuid();
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
        command.Parameters.Add("@result", SqlDbType.Binary, 32).Value = archive.Results[0].Id;
        command.CommandText = """
            INSERT dbo.LocalUser (UserId, Username, PasswordSalt, PasswordHash, Iterations,
                RoleName, IsActive, SessionVersion, FailedAttempts)
            VALUES (@actor, CONVERT(nvarchar(36), @actor), CRYPT_GEN_RANDOM(32), CRYPT_GEN_RANDOM(32),
                100000, N'Administrator', 1, NEWID(), 0);
            SELECT ConflictWitnessId FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@result;
            """;
        var value = await command.ExecuteScalarAsync();
        Assert.NotNull(value);
        var identity = new HistoricalVerificationIdentity(archive.Processor, archive.Cut,
            new(2, AvailabilityContainmentV1.PolicyId, Convert.ToHexString(archive.Results[0].Id),
                value is byte[] bytes ? Convert.ToHexString(bytes) : null), HistoricalVerificationBatch.VerificationContract);
        var submissions = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        Assert.True(await submissions.SubmitAsync([
            new(id, actor, DateTimeOffset.UtcNow, mode, [identity])]));
        return (id, actor);
    }
}

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlAdministratorVerificationDispatcherIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    [Fact]
    public async Task PollExecutesOneRequestAtATimeAndDoesNotReplayAfterRestart()
    {
        var seed = new SqlHistoricalVerificationLifecycleIntegrationTests(fixture);
        var (first, _) = await seed.SubmitAsync(HistoricalVerificationRequestMode.Reverify);
        var (second, _) = await seed.SubmitAsync(HistoricalVerificationRequestMode.Reverify);
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        var dispatcher = new SqlServerAdministratorVerificationDispatcher(fixture.ConnectionString);
        await dispatcher.PollAsync(default);
        var states = new[] { (await lifecycle.ReadAsync(first)).State, (await lifecycle.ReadAsync(second)).State };
        Assert.Contains(State.Completed, states);
        Assert.Contains(State.Queued, states);
        await dispatcher.PollAsync(default);
        await new SqlServerAdministratorVerificationDispatcher(fixture.ConnectionString).PollAsync(default);
        var expected = new VerificationProgress(2, State.Completed, null);
        Assert.Equal(expected, await lifecycle.ReadAsync(first));
        Assert.Equal(expected, await lifecycle.ReadAsync(second));
    }
}
