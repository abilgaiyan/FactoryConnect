using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlHistoricalVerificationRequestStoreIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    private async Task<(Guid Actor, List<HistoricalVerificationIdentity> Targets)> SeedAsync()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture)
            .CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var actor = Guid.NewGuid();
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var probe = connection.CreateCommand();
        probe.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
        probe.CommandText = """
            INSERT dbo.LocalUser (UserId, Username, PasswordSalt, PasswordHash, Iterations,
                RoleName, IsActive, SessionVersion, FailedAttempts)
            VALUES (@actor, CONVERT(nvarchar(36), @actor), CRYPT_GEN_RANDOM(32), CRYPT_GEN_RANDOM(32),
                100000, N'Administrator', 1, NEWID(), 0);
            """;
        await probe.ExecuteNonQueryAsync();
        var targets = new List<HistoricalVerificationIdentity>();
        foreach (var result in archive.Results)
        {
            await using var lookup = connection.CreateCommand();
            lookup.CommandText = "SELECT ConflictWitnessId FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@result;";
            lookup.Parameters.Add("@result", SqlDbType.Binary, 32).Value = result.Id;
            var value = await lookup.ExecuteScalarAsync();
            Assert.NotNull(value);
            targets.Add(new(archive.Processor, archive.Cut,
                new(2, AvailabilityContainmentV1.PolicyId, Convert.ToHexString(result.Id),
                    value is byte[] bytes ? Convert.ToHexString(bytes) : null),
                HistoricalVerificationBatch.VerificationContract));
        }
        Assert.Equal(2, targets.Count);
        return (actor, targets);
    }

    [Theory]
    [InlineData(HistoricalVerificationRequestMode.PendingOnly)]
    [InlineData(HistoricalVerificationRequestMode.Reverify)]
    public async Task RunnerProcessesBothBoundariesOnceEvenWhenFirstIsAlreadyVerified(
        HistoricalVerificationRequestMode mode)
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        await new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString)
            .RecordAsync(new(Guid.NewGuid(), targets[0], at, at, HistoricalVerificationOutcome.Verified));
        Assert.True(await store.SubmitAsync([
            new(id, actor, at, mode, [targets[0]]),
            new(id, actor, at, mode, [targets[1]])]));
        var runner = new SqlServerHistoricalVerificationRequestRunner(fixture.ConnectionString);
        var completed = new VerificationProgress(2, VerificationExecutionState.Completed, null);
        Assert.Equal(completed, await runner.RunAsync(id));
        Assert.Equal(completed, await runner.RunAsync(id));

        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        command.CommandText = """
            SELECT t.TargetOrdinal FROM dbo.HistoricalVerificationRequestAttempt a
            JOIN dbo.HistoricalVerificationTarget t ON t.RequestId=a.RequestId AND t.ResultId=a.ResultId
            WHERE a.RequestId=@id ORDER BY t.TargetOrdinal;
            """;
        await using var reader = await command.ExecuteReaderAsync();
        var ordinals = new List<int>();
        while (await reader.ReadAsync()) ordinals.Add(reader.GetInt32(0));
        int[] expected = mode == HistoricalVerificationRequestMode.PendingOnly ? [1] : [0, 1];
        Assert.Equal<int>(expected, ordinals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExactControlRejectsMultipleTargetsBeforeAuthorizingAnyMachine(bool separate)
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        const HistoricalVerificationRequestMode mode = HistoricalVerificationRequestMode.Reverify;
        HistoricalVerificationRequestBatch[] batches = separate
            ? [new(id, actor, at, mode, [targets[0]]), new(id, actor, at, mode, [targets[1]])]
            : [new(id, actor, at, mode, targets)];
        Assert.True(await store.SubmitAsync(batches));
        static Task<bool> Unexpected(Guid _) => throw new InvalidOperationException("Partial scope authorization.");
        Assert.Null(await store.ReadOrCancelExactAsync(id, null, Unexpected));
        Assert.Null(await store.ReadOrCancelExactAsync(id, actor, Unexpected));
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        Assert.Equal(VerificationExecutionState.Queued, (await lifecycle.ReadAsync(id)).State);
    }

    [Fact]
    public async Task ForeignSessionCannotPublishOrAdoptAnUnrelatedAttempt()
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var submissions = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        Assert.True(await submissions.SubmitAsync([
            new(id, actor, at, HistoricalVerificationRequestMode.Reverify, targets)]));
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        await using var owner = await lifecycle.TryClaimAsync(id);
        Assert.NotNull(owner);
        var claim = new VerificationRequestClaim(id, 1);
        var attempt = new HistoricalVerificationAttempt(Guid.NewGuid(), targets[0], at, at,
            HistoricalVerificationOutcome.Verified);
        await using var other = fixture.CreateConnection();
        await other.OpenAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlServerHistoricalVerificationAttemptStore.RecordOnConnectionAsync(other, attempt, claim, default));
        await using var probe = other.CreateCommand();
        probe.Parameters.Add("@attempt", SqlDbType.UniqueIdentifier).Value = attempt.AttemptId;
        probe.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        probe.CommandText = "SELECT COUNT(*) FROM dbo.OperationalMetricVerificationAttempt WHERE AttemptId=@attempt;";
        Assert.Equal(0, (int)(await probe.ExecuteScalarAsync())!);

        // The same result verified independently cannot be retroactively credited to the request.
        await new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString).RecordAsync(attempt);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlServerHistoricalVerificationAttemptStore.RecordOnConnectionAsync(other, attempt, claim, default));
        probe.CommandText = "SELECT COUNT(*) FROM dbo.HistoricalVerificationRequestAttempt WHERE RequestId=@id;";
        Assert.Equal(0, (int)(await probe.ExecuteScalarAsync())!);
        probe.Parameters.Add("@wrong", SqlDbType.Binary, 32).Value =
            Convert.FromHexString(targets[1].Publication.ResultId!);
        probe.CommandText = """
            INSERT dbo.HistoricalVerificationRequestAttempt (RequestId, ResultId, ClaimNumber, AttemptId)
            VALUES (@id, @wrong, 1, @attempt);
            """;
        Assert.Equal(51026, (await Assert.ThrowsAsync<SqlException>(() => probe.ExecuteNonQueryAsync())).Number);
    }

    [Fact]
    public async Task ReclaimedExplicitBatchRunsOnlyUnlinkedTargetsDespiteIndependentVerification()
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var submissions = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        Assert.True(await submissions.SubmitAsync([
            new(id, actor, at, HistoricalVerificationRequestMode.Reverify, targets)]));
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        // Hold the same non-pooled owner session across the simulated interrupted verification.
        var settings = new SqlConnectionStringBuilder(fixture.ConnectionString) { Pooling = false, ConnectRetryCount = 0 };
        await using var connection = new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        await using var probe = connection.CreateCommand();
        probe.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value =
            SqlServerHistoricalVerificationLifecycle.Resource(id);
        probe.CommandText = """
            DECLARE @rc int;
            EXEC @rc=sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                @LockOwner='Session', @LockTimeout=5000, @DbPrincipal='public';
            SELECT @rc;
            """;
        Assert.InRange((int)(await probe.ExecuteScalarAsync())!, 0, 1);
        probe.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        probe.CommandText = """
            INSERT dbo.HistoricalVerificationLifecycle (RequestId, EventNumber, ExecutionState, RecordedAtUtc)
            VALUES (@id, 1, 1, SYSUTCDATETIME());
            """;
        await probe.ExecuteNonQueryAsync();
        var attempts = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        await attempts.RecordAsync(new(Guid.NewGuid(), targets[1], at, at, HistoricalVerificationOutcome.Verified));
        var first = new HistoricalVerificationAttempt(Guid.NewGuid(), targets[0], at, at,
            HistoricalVerificationOutcome.IntegrityDiscrepancy);
        await SqlServerHistoricalVerificationAttemptStore.RecordOnConnectionAsync(connection, first,
            new VerificationRequestClaim(id, 1), default);
        probe.CommandText = """
            DECLARE @rc int;
            EXEC @rc=sys.sp_releaseapplock @Resource=@resource, @LockOwner='Session', @DbPrincipal='public';
            SELECT @rc;
            """;
        Assert.Equal(0, (int)(await probe.ExecuteScalarAsync())!);
        await using var recovered = await lifecycle.TryClaimAsync(id);
        Assert.NotNull(recovered);
        var result = await recovered.ExecuteNextBatchAsync();
        Assert.Equal(2, result.Selection.Batch.Identities.Count);
        Assert.Equal(targets[1], Assert.Single(result.Attempts).Identity);
        Assert.Equal(HistoricalVerificationStatus.Invalid, await attempts.ReadStatusAsync(targets[0]));
        probe.CommandText = "SELECT COUNT(*) FROM dbo.HistoricalVerificationRequestAttempt WHERE RequestId=@id;";
        Assert.Equal(2, (int)(await probe.ExecuteScalarAsync())!);
        Assert.Equal(VerificationExecutionState.Completed, (await recovered.CompleteAsync()).State);
    }

    [Fact]
    public async Task InFlightAttemptRemainsBoundToOriginatingClaimDuringCancellation()
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var submissions = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        Assert.True(await submissions.SubmitAsync([
            new(id, actor, at, HistoricalVerificationRequestMode.Reverify, targets)]));
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        // Hold the same non-pooled owner session across the simulated verification and cancellation.
        var settings = new SqlConnectionStringBuilder(fixture.ConnectionString) { Pooling = false, ConnectRetryCount = 0 };
        await using var connection = new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        await using var probe = connection.CreateCommand();
        probe.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value =
            SqlServerHistoricalVerificationLifecycle.Resource(id);
        probe.CommandText = """
            DECLARE @rc int;
            EXEC @rc=sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                @LockOwner='Session', @LockTimeout=5000, @DbPrincipal='public';
            SELECT @rc;
            """;
        Assert.InRange((int)(await probe.ExecuteScalarAsync())!, 0, 1);
        probe.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        probe.CommandText = """
            INSERT dbo.HistoricalVerificationLifecycle (RequestId, EventNumber, ExecutionState, RecordedAtUtc)
            VALUES (@id, 1, 1, SYSUTCDATETIME());
            """;
        await probe.ExecuteNonQueryAsync();
        Assert.Equal(VerificationExecutionState.CancellationRequested, (await lifecycle.CancelAsync(id, actor)).State);
        var claim = new VerificationRequestClaim(id, 1);
        var attempt = new HistoricalVerificationAttempt(Guid.NewGuid(), targets[0], at, DateTimeOffset.UtcNow,
            HistoricalVerificationOutcome.IntegrityDiscrepancy);
        await SqlServerHistoricalVerificationAttemptStore.RecordOnConnectionAsync(connection, attempt, claim, default);
        await SqlServerHistoricalVerificationAttemptStore.RecordOnConnectionAsync(connection, attempt, claim, default);
        probe.CommandText = "SELECT ClaimNumber FROM dbo.HistoricalVerificationRequestAttempt WHERE RequestId=@id;";
        Assert.Equal(1, (int)(await probe.ExecuteScalarAsync())!);
        probe.CommandText = "DELETE dbo.HistoricalVerificationRequestAttempt WHERE RequestId=@id;";
        Assert.Equal(51025, (await Assert.ThrowsAsync<SqlException>(() => probe.ExecuteNonQueryAsync())).Number);
        Assert.Equal(HistoricalVerificationStatus.Invalid,
            await new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString).ReadStatusAsync(targets[0]));
    }

    [Fact]
    public async Task LostSessionDuringCleanupPreservesOriginalCancellation()
    {
        var (actor, targets) = await SeedAsync();
        var batch = new HistoricalVerificationRequestBatch(Guid.NewGuid(), actor, DateTimeOffset.UtcNow,
            HistoricalVerificationRequestMode.Reverify, targets);
        var settings = new SqlConnectionStringBuilder(fixture.ConnectionString)
            { Pooling = false, ConnectRetryCount = 0 };
        await using var owner = new SqlConnection(settings.ConnectionString);
        await owner.OpenAsync();
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var cancellation = new OperationCanceledException(new CancellationToken(true));
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            executor.ExecuteRequestedAsync(batch, owner, 1, async _ =>
            {
                await owner.CloseAsync();
                throw cancellation;
            }, CancellationToken.None));
        Assert.Same(cancellation, error);
        Assert.IsAssignableFrom<Exception>(error.Data["ProcessorReleaseFailure"]);
        Assert.Equal(ConnectionState.Closed, owner.State);
    }

    [Fact]
    public async Task ClaimedExecutionStopsAtEachBoundaryAndSkipsResolvedTargets()
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        var attempts = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        Assert.True(await store.SubmitAsync([
            new(id, actor, at, HistoricalVerificationRequestMode.PendingOnly, [targets[1]]),
            new(id, actor, at, HistoricalVerificationRequestMode.PendingOnly, [targets[0]])]));
        await attempts.RecordAsync(new(Guid.NewGuid(), targets[1], at, at, HistoricalVerificationOutcome.Verified));
        await using var owner = await lifecycle.TryClaimAsync(id);
        Assert.NotNull(owner);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            owner.ExecuteNextBatchAsync(new CancellationToken(true)));
        var first = await owner.ExecuteNextBatchAsync();
        Assert.Empty(first.Attempts);
        Assert.Equal(1, first.Selection.NextTargetOrdinal);
        await using var audit = fixture.CreateConnection();
        await audit.OpenAsync();
        await using var links = audit.CreateCommand();
        links.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        links.CommandText = "SELECT COUNT(*) FROM dbo.HistoricalVerificationRequestAttempt WHERE RequestId=@id;";
        Assert.Equal(0, (int)(await links.ExecuteScalarAsync())!);
        Assert.Equal(HistoricalVerificationStatus.Pending, await attempts.ReadStatusAsync(targets[0]));
        var second = await owner.ExecuteNextBatchAsync();
        Assert.Null(second.Selection.NextTargetOrdinal);
        var attempt = Assert.Single(second.Attempts);
        links.CommandText = "SELECT AttemptId FROM dbo.HistoricalVerificationRequestAttempt WHERE RequestId=@id;";
        Assert.Equal(attempt.AttemptId, (Guid)(await links.ExecuteScalarAsync())!);
        Assert.Equal(targets[0], attempt.Identity);
        Assert.Equal(HistoricalVerificationOutcome.Verified, attempt.Outcome);
        Assert.Equal(HistoricalVerificationStatus.Verified, await attempts.ReadStatusAsync(targets[0]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.ExecuteNextBatchAsync());
        Assert.Equal(VerificationExecutionState.Running, (await owner.ReadAsync()).State);
        Assert.Equal(VerificationExecutionState.Completed, (await owner.CompleteAsync()).State);
    }

    [Fact]
    public async Task ExplicitBatchRechecksResolvedResultsWithoutClearingAnIntegrityDiscrepancy()
    {
        var (actor, targets) = await SeedAsync();
        var at = DateTimeOffset.UtcNow;
        var attempts = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        await attempts.RecordAsync(new(Guid.NewGuid(), targets[0], at, at, HistoricalVerificationOutcome.IntegrityDiscrepancy));
        await attempts.RecordAsync(new(Guid.NewGuid(), targets[1], at, at, HistoricalVerificationOutcome.Verified));
        var pendingId = Guid.NewGuid();
        Assert.True(await store.SubmitAsync([
            new(pendingId, actor, at, HistoricalVerificationRequestMode.PendingOnly, targets)]));
        await using var pending = await lifecycle.TryClaimAsync(pendingId);
        Assert.NotNull(pending);
        Assert.Empty((await pending.ExecuteNextBatchAsync()).Attempts);

        // Retain the first request session. The processor lock must already be available.
        var id = Guid.NewGuid();
        Assert.True(await store.SubmitAsync([
            new(id, actor, at, HistoricalVerificationRequestMode.Reverify, [targets[1], targets[0]])]));
        await using var owner = await lifecycle.TryClaimAsync(id);
        Assert.NotNull(owner);
        var result = await owner.ExecuteNextBatchAsync();
        Assert.Collection(result.Attempts,
            item => Assert.Equal(targets[1], item.Identity),
            item => Assert.Equal(targets[0], item.Identity));
        Assert.All(result.Attempts, item => Assert.Equal(HistoricalVerificationOutcome.Verified, item.Outcome));
        Assert.Equal(HistoricalVerificationStatus.Invalid, await attempts.ReadStatusAsync(targets[0]));
        Assert.Equal(HistoricalVerificationStatus.Verified, await attempts.ReadStatusAsync(targets[1]));
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt a
            JOIN dbo.HistoricalVerificationRequestAttempt l ON a.AttemptId=l.AttemptId AND a.ResultId=l.ResultId
            WHERE a.AttemptId IN (@first, @second) AND l.RequestId=@request AND l.ClaimNumber=1;
            """;
        command.Parameters.Add("@request", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@first", SqlDbType.UniqueIdentifier).Value = result.Attempts[0].AttemptId;
        command.Parameters.Add("@second", SqlDbType.UniqueIdentifier).Value = result.Attempts[1].AttemptId;
        Assert.Equal(2L, (long)(await command.ExecuteScalarAsync())!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReclaimedRequestPreservesBatchBoundaryAndHonoursCancellation(bool cancel)
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        Assert.True(await store.SubmitAsync([
            new(id, actor, at, HistoricalVerificationRequestMode.Reverify, [targets[0]]),
            new(id, actor, at, HistoricalVerificationRequestMode.Reverify, [targets[1]])]));
        await using (var original = await lifecycle.TryClaimAsync(id))
        {
            Assert.NotNull(original);
            Assert.Single((await original.ExecuteNextBatchAsync()).Attempts);
        }
        await using var sync = fixture.CreateConnection();
        await sync.OpenAsync();
        await using var transaction = sync.BeginTransaction();
        await using var command = sync.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @rc int;
            EXEC @rc=sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=5000, @DbPrincipal='public';
            SELECT @rc;
            """;
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value =
            SqlServerHistoricalVerificationLifecycle.Resource(id);
        Assert.InRange((int)(await command.ExecuteScalarAsync())!, 0, 1);
        await transaction.RollbackAsync();

        await using var recovered = await lifecycle.TryClaimAsync(id);
        Assert.NotNull(recovered);
        var skipped = await recovered.ExecuteNextBatchAsync();
        Assert.Empty(skipped.Attempts);
        Assert.Equal(1, skipped.Selection.NextTargetOrdinal);
        if (cancel)
        {
            await lifecycle.CancelAsync(id, actor);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recovered.ExecuteNextBatchAsync());
            Assert.Equal(VerificationExecutionState.Cancelled, (await recovered.CompleteAsync()).State);
        }
        else
        {
            var last = await recovered.ExecuteNextBatchAsync();
            Assert.Equal(targets[1], Assert.Single(last.Attempts).Identity);
            Assert.Null(last.Selection.NextTargetOrdinal);
        }
    }

    [Fact]
    public async Task CancelledRequestRetainsItsCompletedAttemptAfterAcknowledgement()
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        Assert.True(await store.SubmitAsync([
            new(id, actor, DateTimeOffset.UtcNow, HistoricalVerificationRequestMode.Reverify, [targets[0]])]));
        await using var owner = await lifecycle.TryClaimAsync(id);
        Assert.NotNull(owner);
        Assert.Single((await owner.ExecuteNextBatchAsync()).Attempts);
        Task<bool> Allow(Guid machine) => Task.FromResult(machine == targets[0].SourceCut.StreamId.MachineId.Value);
        var active = await store.ReadOrCancelExactAsync(id, actor, Allow);
        Assert.NotNull(active);
        Assert.Equal("CancellationRequested", active.Value.State);
        Assert.Null(active.Value.AttemptRecorded);
        Assert.Null(active.Value.AttemptOutcome);
        await owner.AcknowledgeCancellationAsync();
        Assert.Null(await store.ReadOrCancelExactAsync(id, null, _ => Task.FromResult(false)));
        var terminal = await store.ReadOrCancelExactAsync(id, null, Allow);
        Assert.NotNull(terminal);
        Assert.Equal("Cancelled", terminal.Value.State);
        Assert.True(terminal.Value.AttemptRecorded);
        Assert.Equal("Verified", terminal.Value.AttemptOutcome);
    }

    [Fact]
    public async Task CancellationBeforeNextBatchPreventsFurtherAttempts()
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        var attempts = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        Assert.True(await store.SubmitAsync([
            new(id, actor, at, HistoricalVerificationRequestMode.Reverify, [targets[0]]),
            new(id, actor, at, HistoricalVerificationRequestMode.Reverify, [targets[1]])]));
        await using var owner = await lifecycle.TryClaimAsync(id);
        Assert.NotNull(owner);
        Assert.Single((await owner.ExecuteNextBatchAsync()).Attempts);
        await lifecycle.CancelAsync(id, actor);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner.ExecuteNextBatchAsync());
        Assert.Equal(VerificationExecutionState.Cancelled, (await owner.AcknowledgeCancellationAsync()).State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.ExecuteNextBatchAsync());
        Assert.Equal(HistoricalVerificationStatus.Pending, await attempts.ReadStatusAsync(targets[1]));
    }

    [Fact]
    public async Task SubmissionIsAtomicExactAndImmutable()
    {
        var (actor, targets) = await SeedAsync();
        var request = Guid.NewGuid();
        var at = DateTimeOffset.UnixEpoch.AddTicks(1234567);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var probe = connection.CreateCommand();
        probe.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = request;
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        HistoricalVerificationRequestBatch Batch(HistoricalVerificationIdentity target) =>
            new(request, actor, at, HistoricalVerificationRequestMode.PendingOnly, [target]);
        var first = Batch(targets[0]);
        var last = Batch(targets[1]);
        var missing = Batch(new(targets[0].ProcessorId, targets[0].SourceCut,
            new(2, AvailabilityContainmentV1.PolicyId, new string('0', 64), null),
            HistoricalVerificationBatch.VerificationContract));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SubmitAsync([first, first]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.SubmitAsync([first, last], new CancellationToken(true)));
        await Assert.ThrowsAsync<MissingContainmentHistoricalAuthorityException>(() =>
            store.SubmitAsync([first, missing]));
        probe.CommandText = """
            SELECT (SELECT COUNT(*) FROM dbo.HistoricalVerificationRequest WHERE RequestId=@id)
                 + (SELECT COUNT(*) FROM dbo.HistoricalVerificationTarget WHERE RequestId=@id);
            """;
        Assert.Equal(0, (int)(await probe.ExecuteScalarAsync())!);

        var created = await Task.WhenAll(store.SubmitAsync([first, last]), store.SubmitAsync([first, last]));
        Assert.NotEqual(created[0], created[1]);
        Assert.Equal(3, (int)(await probe.ExecuteScalarAsync())!);
        Assert.False(await store.SubmitAsync([first, last]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([last, first]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([
            new(request, actor, at, HistoricalVerificationRequestMode.Reverify, targets)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([
            new(request, actor, at.AddTicks(1), HistoricalVerificationRequestMode.PendingOnly, targets)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([
            new(request, Guid.NewGuid(), at, HistoricalVerificationRequestMode.PendingOnly, targets)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([
            new(request, actor, at, HistoricalVerificationRequestMode.PendingOnly, targets)]));
        var cut = targets[0].SourceCut;
        var wrong = Batch(new(targets[0].ProcessorId,
            new(cut.ProcessorId, cut.StreamId, new MetricInputPosition(cut.Position.Value == 1 ? 2UL : 1UL)),
            targets[0].Publication, HistoricalVerificationBatch.VerificationContract));
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => store.SubmitAsync([wrong, last]));

        probe.CommandText = "UPDATE dbo.HistoricalVerificationRequest SET RequestMode=2 WHERE RequestId=@id;";
        Assert.Equal(51022, (await Assert.ThrowsAsync<SqlException>(() => probe.ExecuteNonQueryAsync())).Number);
        probe.CommandText = "DELETE dbo.HistoricalVerificationTarget WHERE RequestId=@id;";
        Assert.Equal(51023, (await Assert.ThrowsAsync<SqlException>(() => probe.ExecuteNonQueryAsync())).Number);
        Assert.False(await store.SubmitAsync([first, last]));
    }

    [Fact]
    public async Task ReadsExactPersistedBoundariesAndOrderWithoutClaimingOrFiltering()
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UnixEpoch.AddTicks(1234567);
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        var reader = new SqlServerHistoricalVerificationRequestReader(fixture.ConnectionString);
        var attempts = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        HistoricalVerificationRequestBatch Single(HistoricalVerificationIdentity target) =>
            new(id, actor, at, HistoricalVerificationRequestMode.PendingOnly, [target]);
        Assert.True(await store.SubmitAsync([Single(targets[1]), Single(targets[0])]));
        await attempts.RecordAsync(new(Guid.NewGuid(), targets[1], at, at.AddTicks(1),
            HistoricalVerificationOutcome.IntegrityDiscrepancy));
        var first = await reader.ReadBatchAsync(id, 0);
        Assert.Equal(id, first.Batch.RequestId);
        Assert.Equal(actor, first.Batch.RequestedByUserId);
        Assert.Equal(at, first.Batch.RequestedAtUtc);
        Assert.Equal(HistoricalVerificationRequestMode.PendingOnly, first.Batch.Mode);
        Assert.Equal(0, first.BatchOrdinal);
        Assert.Equal(0, first.FirstTargetOrdinal);
        Assert.Equal(1, first.NextTargetOrdinal);
        Assert.Equal(targets[1], Assert.Single(first.Batch.Identities));
        var last = await reader.ReadBatchAsync(id, first.NextTargetOrdinal.GetValueOrDefault());
        Assert.Equal(1, last.BatchOrdinal);
        Assert.Equal(1, last.FirstTargetOrdinal);
        Assert.Null(last.NextTargetOrdinal);
        Assert.Equal(targets[0], Assert.Single(last.Batch.Identities));
        Assert.Equal(HistoricalVerificationStatus.Invalid, await attempts.ReadStatusAsync(targets[1]));
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(fixture.ConnectionString);
        Assert.Equal(VerificationExecutionState.Queued, (await lifecycle.ReadAsync(id)).State);

        var other = Guid.NewGuid();
        Assert.True(await store.SubmitAsync([
            new(other, actor, at, HistoricalVerificationRequestMode.Reverify, [targets[1], targets[0]])]));
        var together = await reader.ReadBatchAsync(other, 0);
        Assert.Equal(HistoricalVerificationRequestMode.Reverify, together.Batch.Mode);
        Assert.Equal<HistoricalVerificationIdentity>([targets[1], targets[0]], together.Batch.Identities);
        Assert.Null(together.NextTargetOrdinal);
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadBatchAsync(other, 1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.ReadBatchAsync(other, 2));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => reader.ReadBatchAsync(Guid.NewGuid(), 0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsUnsupportedContractOrMissingTail(bool unsupported)
    {
        var (actor, targets) = await SeedAsync();
        var id = Guid.NewGuid();
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT dbo.HistoricalVerificationRequest
                (RequestId, RequestedByUserId, RequestedAtUtc, RequestMode, VerificationContractKey, TargetCount)
            VALUES (@id, @actor, SYSUTCDATETIME(), 1, @key, @count);
            INSERT dbo.HistoricalVerificationTarget (RequestId, TargetCount, TargetOrdinal, BatchOrdinal, ResultId)
            VALUES (@id, @count, 0, 0, @result);
            """;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
        command.Parameters.Add("@count", SqlDbType.Int).Value = unsupported ? 1 : 2;
        command.Parameters.Add("@key", SqlDbType.VarBinary, 512).Value =
            SqlServerHistoricalVerificationAttemptStore.EncodeContract(
                HistoricalVerificationBatch.VerificationContract + (unsupported ? "\0" : ""));
        command.Parameters.Add("@result", SqlDbType.Binary, 32).Value =
            Convert.FromHexString(targets[0].Publication.ResultId!);
        await command.ExecuteNonQueryAsync();
        var reader = new SqlServerHistoricalVerificationRequestReader(fixture.ConnectionString);
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadBatchAsync(id, 0));
    }

    [Fact]
    public async Task RejectsInvalidCoordinatesAndCancellationBeforeOpeningSql()
    {
        var reader = new SqlServerHistoricalVerificationRequestReader("invalid");
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadBatchAsync(Guid.Empty, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.ReadBatchAsync(Guid.NewGuid(), -1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reader.ReadBatchAsync(Guid.NewGuid(), 0, new CancellationToken(true)));
    }
}
