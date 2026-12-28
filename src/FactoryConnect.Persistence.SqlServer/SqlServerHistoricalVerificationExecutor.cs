using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Verifies one immutable archived result, not current publication membership.</summary>
public sealed class SqlServerHistoricalVerificationExecutor(string connectionString)
{
    private sealed record AttemptWriter(SqlConnection Connection, VerificationRequestClaim? Claim);

    public const string VerificationContract = HistoricalVerificationBatch.VerificationContract;

    public async Task<HistoricalVerificationAttempt> ExecuteAsync(HistoricalVerificationIdentity identity,
        CancellationToken cancellationToken = default) =>
        await ExecuteCoreAsync(identity, null, cancellationToken);

    private async Task<HistoricalVerificationAttempt> ExecuteCoreAsync(HistoricalVerificationIdentity identity,
        AttemptWriter? owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (identity.VerificationContract != VerificationContract)
            throw new ArgumentException("Unsupported verification contract.", nameof(identity));
        cancellationToken.ThrowIfCancellationRequested();
        var attemptId = Guid.NewGuid();
        var started = DateTimeOffset.UtcNow;
        var outcome = await VerifyAsync(identity, cancellationToken);
        var completed = DateTimeOffset.UtcNow;
        var attempt = new HistoricalVerificationAttempt(attemptId, identity, started,
            completed < started ? started : completed, outcome);
        // The read transaction has ended. A bounded independent token allows recording
        // cancellation without treating the cancelled verification as a success.
        using var persistence = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await PersistAsync(owner, attempt, persistence.Token);
        return attempt;
    }

    /// <summary>Coordinates incremental workers and skips durably resolved results.</summary>
    public async Task<IReadOnlyList<HistoricalVerificationAttempt>> ExecutePendingBatchAsync(
        IReadOnlyList<HistoricalVerificationIdentity> identities, CancellationToken cancellationToken = default)
    {
        var work = HistoricalVerificationBatch.Snapshot(identities);
        cancellationToken.ThrowIfCancellationRequested();
        // Session ownership survives individual attempt commits. Never reconnect a lost owner.
        var settings = new SqlConnectionStringBuilder(connectionString) { Pooling = false, ConnectRetryCount = 0 };
        await using var connection = new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await AcquireProcessorAsync(connection, ProcessorResource(work), cancellationToken);
        return await ExecutePendingCoreAsync(work, new AttemptWriter(connection, null), null, cancellationToken);
    }

    // Both automatic discovery and administrator execution use the same lock namespace.
    private static string ProcessorResource(IReadOnlyList<HistoricalVerificationIdentity> work) =>
        "FactoryConnect:HistoricalVerification:archive-result:1:" +
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                StringOrderKeyV2Codec.Encode(work[0].ProcessorId.Value)));

    private static async Task AcquireProcessorAsync(SqlConnection connection, string resource,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 20;
        command.CommandText = "DECLARE @result int; EXEC @result = sys.sp_getapplock " +
            "@Resource=@resource, @LockMode='Exclusive', @LockOwner='Session', " +
            "@DbPrincipal='public', @LockTimeout=15000; SELECT @result;";
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = resource;
        int result;
        try
        {
            result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken),
                System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (SqlException error) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("Verification ownership cancelled.", error, cancellationToken);
        }
        if (result == -2) throw new OperationCanceledException("Verification ownership cancelled.", cancellationToken);
        if (result == -1) throw new TimeoutException("Verification ownership timed out.");
        if (result < 0) throw new InvalidOperationException($"Verification ownership failed: {result}.");
    }

    internal async Task<IReadOnlyList<HistoricalVerificationAttempt>> ExecuteRequestedAsync(
        HistoricalVerificationRequestBatch batch, SqlConnection owner, int claimNumber,
        Func<CancellationToken, Task> ensureRunning, CancellationToken token)
    {
        var writer = new AttemptWriter(owner, new VerificationRequestClaim(batch.RequestId, claimNumber));
        var resource = ProcessorResource(batch.Identities);
        await AcquireProcessorAsync(owner, resource, token);
        IReadOnlyList<HistoricalVerificationAttempt> attempts;
        try
        {
            // Cancellation can be requested while waiting behind automatic verification.
            await ensureRunning(token);
            attempts = batch.Mode switch
            {
                HistoricalVerificationRequestMode.PendingOnly =>
                    await ExecutePendingCoreAsync(batch.Identities, writer, ensureRunning, token),
                HistoricalVerificationRequestMode.Reverify =>
                    await ExecuteBatchCoreAsync(batch.Identities, writer, token),
                _ => throw new InvalidDataException("Unknown request mode.")
            };
        }
        catch (Exception failure)
        {
            try
            {
                await ReleaseProcessorAsync(owner, resource);
            }
            catch (Exception cleanup)
            {
                // Preserve the original exception, including its cancellation token and stack.
                failure.Data["ProcessorReleaseFailure"] = cleanup;
            }
            throw;
        }

        await ReleaseProcessorAsync(owner, resource);
        return attempts;
    }

    private static async Task ReleaseProcessorAsync(SqlConnection owner, string resource)
    {
        try
        {
            await using var release = owner.CreateCommand();
            release.CommandText = """
                DECLARE @rc int;
                EXEC @rc=sys.sp_releaseapplock @Resource=@resource, @LockOwner='Session', @DbPrincipal='public';
                SELECT @rc;
                """;
            release.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = resource;
            if (await release.ExecuteScalarAsync(CancellationToken.None) is not 0)
                throw new InvalidOperationException("Could not release verification processor ownership.");
        }
        catch
        {
            // Never reuse a non-pooled session with uncertain lock ownership.
            await owner.CloseAsync();
            throw;
        }
    }

    private async Task<IReadOnlyList<HistoricalVerificationAttempt>> ExecutePendingCoreAsync(
        IReadOnlyList<HistoricalVerificationIdentity> work, AttemptWriter writer,
        Func<CancellationToken, Task>? ensureRunning, CancellationToken cancellationToken)
    {
        var store = new SqlServerHistoricalVerificationAttemptStore(connectionString);
        var pending = new List<HistoricalVerificationIdentity>(work.Count);
        foreach (var identity in work)
        {
            if (await store.ReadStatusAsync(identity, cancellationToken) == HistoricalVerificationStatus.Pending)
                pending.Add(identity);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (ensureRunning is not null) await ensureRunning(cancellationToken);
        var attempts = pending.Count == 0
            ? Array.Empty<HistoricalVerificationAttempt>()
            : await ExecuteBatchCoreAsync(pending, writer, cancellationToken);
        return attempts;
    }

    /// <summary>Verifies a bounded exact-cut batch; evidence failures are isolated by fresh single-result reads.</summary>
    public async Task<IReadOnlyList<HistoricalVerificationAttempt>> ExecuteBatchAsync(
        IReadOnlyList<HistoricalVerificationIdentity> identities, CancellationToken cancellationToken = default)
    {
        return await ExecuteBatchCoreAsync(HistoricalVerificationBatch.Snapshot(identities), null, cancellationToken);
    }

    private async Task<IReadOnlyList<HistoricalVerificationAttempt>> ExecuteBatchCoreAsync(
        IReadOnlyList<HistoricalVerificationIdentity> work, AttemptWriter? owner, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var started = DateTimeOffset.UtcNow;
        bool verified;
        try
        {
            await VerifyBatchAsync(work.ToArray(), cancellationToken);
            verified = true;
        }
        catch (SqlException error) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(
                "Historical batch verification was cancelled.",
                error,
                cancellationToken);
        }
        catch (Exception error) when (error is IOperationalMetricReportingReadFailure or InvalidDataException)
        {
            verified = false;
        }
        var attempts = new List<HistoricalVerificationAttempt>(work.Count);
        if (!verified)
        {
            // Never reuse a failed transaction or infer individual outcomes from a batch failure.
            foreach (var identity in work)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempts.Add(await ExecuteCoreAsync(identity, owner, cancellationToken));
            }
            return attempts;
        }
        var completed = DateTimeOffset.UtcNow;
        using var persistence = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var identity in work)
        {
            var attempt = new HistoricalVerificationAttempt(Guid.NewGuid(), identity, started,
                completed < started ? started : completed, HistoricalVerificationOutcome.Verified);
            await PersistAsync(owner, attempt, persistence.Token);
            attempts.Add(attempt);
        }
        return attempts;
    }

    private Task PersistAsync(AttemptWriter? owner, HistoricalVerificationAttempt attempt, CancellationToken token) =>
        owner is null
            ? new SqlServerHistoricalVerificationAttemptStore(connectionString).RecordAsync(attempt, token)
            : SqlServerHistoricalVerificationAttemptStore.RecordOnConnectionAsync(owner.Connection, attempt, owner.Claim, token);

    private async Task VerifyBatchAsync(HistoricalVerificationIdentity[] work, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await SqlServerOperationalMetricProjectionProcessorGate.AcquireAsync(connection, transaction,
            work[0].ProcessorId, OperationalMetricProjectionProcessorGateMode.Shared, token);
        var payloads = new List<ReadOnlyMemory<byte>>(work.Length);
        foreach (var identity in work)
        {
            var id = Convert.FromHexString(identity.Publication.ResultId!);
            await SqlServerHistoricalVerificationAttemptStore.RequireAuthorityAsync(connection, transaction, identity, id, token);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT ResultPayload FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@id;";
            command.Parameters.Add("@id", SqlDbType.Binary, 32).Value = id;
            if (await command.ExecuteScalarAsync(token) is not byte[] payload)
                throw new MissingContainmentHistoricalAuthorityException("Archived result payload is absent.");
            var single = ContainmentArchiveBatch.Preflight([(ReadOnlyMemory<byte>)payload]);
            if (!single.Results[0].Id.AsSpan().SequenceEqual(id) || single.Processor != identity.ProcessorId || single.Cut != identity.SourceCut)
                throw new ContainmentHistoricalIntegrityException("Archived payload contradicts verification identity.");
            payloads.Add(payload);
        }
        var ordered = ContainmentArchiveBatch.Preflight(payloads);
        var handoffs = await SqlContainmentArchiveTransaction.VerifyExistingAsync(connection, transaction, payloads, token);
        if (handoffs.Count != work.Length || ordered.Results.Count != work.Length)
            throw new ContainmentHistoricalIntegrityException("Unexpected verified batch inventory.");
        for (var i = 0; i < handoffs.Count; i++)
        {
            var result = ordered.Results[i];
            _ = handoffs[i].Read(connection, transaction, result.Id, result.Document.Key, ordered.Cut, token);
        }
        token.ThrowIfCancellationRequested();
        await transaction.CommitAsync(token);
    }

    private async Task<HistoricalVerificationOutcome> VerifyAsync(HistoricalVerificationIdentity identity,
        CancellationToken cancellationToken)
    {
        var resultId = Convert.FromHexString(identity.Publication.ResultId!);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await SqlServerOperationalMetricProjectionProcessorGate.AcquireAsync(connection, transaction,
            identity.ProcessorId, OperationalMetricProjectionProcessorGateMode.Shared, cancellationToken);
        // Reject unbound requests before classifying evidence failures. The attempt FK
        // cannot represent an absent result, and a foreign identity must not poison status.
        await SqlServerHistoricalVerificationAttemptStore.RequireAuthorityAsync(connection, transaction,
            identity, resultId, cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT ResultPayload FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@id;";
            command.Parameters.Add("@id", SqlDbType.Binary, 32).Value = resultId;
            if (await command.ExecuteScalarAsync(cancellationToken) is not byte[] payload)
                throw new MissingContainmentHistoricalAuthorityException("Archived result payload is absent.");
            ContainmentArchiveBatch batch;
            try { batch = ContainmentArchiveBatch.Preflight([(ReadOnlyMemory<byte>)payload]); }
            catch (InvalidDataException error)
            { throw new ContainmentHistoricalIntegrityException("Malformed archived result.", error); }
            var result = batch.Results[0];
            if (!result.Id.AsSpan().SequenceEqual(resultId) || batch.Processor != identity.ProcessorId ||
                batch.Cut != identity.SourceCut)
                throw new ContainmentHistoricalIntegrityException("Archived payload contradicts verification identity.");
            var handoffs = await SqlContainmentArchiveTransaction.VerifyExistingAsync(connection, transaction,
                [(ReadOnlyMemory<byte>)payload], cancellationToken);
            if (handoffs.Count != 1)
                throw new ContainmentHistoricalIntegrityException("Unexpected verified result count.");
            _ = handoffs[0].Read(connection, transaction, resultId, result.Document.Key, batch.Cut, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await transaction.CommitAsync(cancellationToken);
            return HistoricalVerificationOutcome.Verified;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { return HistoricalVerificationOutcome.Cancelled; }
        catch (Exception error) when (error is IOperationalMetricReportingReadFailure)
        {
            return ((IOperationalMetricReportingReadFailure)error).ReportingFailure switch
            {
                OperationalMetricReportingReadFailure.Integrity => HistoricalVerificationOutcome.IntegrityDiscrepancy,
                OperationalMetricReportingReadFailure.MissingHistoricalAuthority => HistoricalVerificationOutcome.MissingHistoricalAuthority,
                OperationalMetricReportingReadFailure.UnsupportedCodec => HistoricalVerificationOutcome.UnsupportedCodec,
                _ => throw new InvalidOperationException("Unknown historical verification failure.", error)
            };
        }
        catch (SqlException) when (cancellationToken.IsCancellationRequested)
        { return HistoricalVerificationOutcome.Cancelled; }
        catch (SqlException) { return HistoricalVerificationOutcome.OperationalFailure; }
        catch (TimeoutException) { return HistoricalVerificationOutcome.OperationalFailure; }
    }
}
