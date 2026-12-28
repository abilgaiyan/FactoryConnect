using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Execution progress only. Even Completed conveys no verification status.
internal enum VerificationExecutionState : byte
{
    Queued = 0,
    Running = 1,
    CancellationRequested = 2,
    Cancelled = 3,
    Completed = 4,
    Failed = 5
}

internal readonly record struct VerificationProgress(
    int EventNumber, VerificationExecutionState State, Guid? CancellationUserId);

internal sealed record VerificationBatchExecution(ResolvedVerificationBatch Selection,
    IReadOnlyList<HistoricalVerificationAttempt> Attempts);

internal sealed class SqlServerHistoricalVerificationLifecycle(string connectionString)
{
    private enum ActionKind { Read, Claim, Cancel, Complete, Fail, Acknowledge }

    public async Task<VerificationProgress> ReadAsync(Guid requestId, CancellationToken token = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        return await ApplyAsync(connection, requestId, ActionKind.Read, null, token);
    }

    // The authenticated administrator ID must come from the caller's authorization boundary.
    public async Task<VerificationProgress> CancelAsync(Guid requestId, Guid actor, CancellationToken token = default)
    {
        if (actor == Guid.Empty) throw new ArgumentException("Cancellation requires an actor.", nameof(actor));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        return await ApplyAsync(connection, requestId, ActionKind.Cancel, actor, token);
    }

    internal static string Resource(Guid requestId) => $"FactoryConnect:VerificationRequest:{requestId:N}";

    // Only the owner session can finish. Closing a session before finishing leaves the
    // last event durable and permits a subsequent claim without a wall-clock lease.
    public async Task<Ownership?> TryClaimAsync(Guid requestId, CancellationToken token = default)
    {
        var options = new SqlConnectionStringBuilder(connectionString) { Pooling = false, ConnectRetryCount = 0 };
        var connection = new SqlConnection(options.ConnectionString);
        var transferred = false;
        try
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                DECLARE @rc int;
                EXEC @rc=sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                    @LockOwner='Session', @LockTimeout=0, @DbPrincipal='public';
                SELECT @rc;
                """;
            command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = Resource(requestId);
            var result = (int)(await command.ExecuteScalarAsync(token))!;
            if (result == -1) return null;
            if (result < 0) throw new InvalidOperationException("Request ownership could not be established.");
            var progress = await ApplyAsync(connection, requestId, ActionKind.Claim, null, token);
            if (progress.State != VerificationExecutionState.Running) return null;
            var owner = new Ownership(connection, requestId, connectionString, progress.EventNumber);
            transferred = true;
            return owner;
        }
        finally
        {
            if (!transferred) await connection.DisposeAsync();
        }
    }

    internal sealed class Ownership(SqlConnection connection, Guid requestId, string source, int claimNumber) : IAsyncDisposable
    {
        private int? _nextOrdinal = 0;
        private int _busy;

        private async Task EnsureRunningAsync(CancellationToken token)
        {
            var progress = await ReadAsync(token);
            if (progress.State == VerificationExecutionState.CancellationRequested)
                throw new OperationCanceledException("Administrator requested cancellation.", token);
            if (progress.State != VerificationExecutionState.Running || progress.EventNumber != claimNumber)
                throw new InvalidOperationException("Verification request is no longer running under this claim.");
        }

        // Resolve the original bounded selection first. Only links from this request count
        // as execution progress. A recorded outcome never confers verified status here.
        private async Task<HistoricalVerificationRequestBatch?> RemainingAsync(
            ResolvedVerificationBatch selection, CancellationToken token)
        {
            var batch = selection.Batch;
            if (claimNumber == 1) return batch;

            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT l.ResultId, l.ClaimNumber
                FROM dbo.HistoricalVerificationTarget t
                JOIN dbo.HistoricalVerificationRequestAttempt l
                  ON l.RequestId=t.RequestId AND l.ResultId=t.ResultId
                WHERE t.RequestId=@request AND t.BatchOrdinal=@batch;
                """;
            command.Parameters.Add("@request", SqlDbType.UniqueIdentifier).Value = requestId;
            command.Parameters.Add("@batch", SqlDbType.Int).Value = selection.BatchOrdinal;
            var recorded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                if (reader.GetInt32(1) >= claimNumber || !recorded.Add(Convert.ToHexString((byte[])reader[0])))
                    throw new InvalidDataException("Ambiguous request attempt history.");
            }

            // Before migration 072 an interrupted explicit run could leave unlinked attempts.
            // Do not silently replay an entire request with no evidence of linked execution.
            if (selection.FirstTargetOrdinal == 0 && recorded.Count == 0 &&
                batch.Mode == HistoricalVerificationRequestMode.Reverify)
                throw new InvalidOperationException("Explicit recovery requires linked first-batch progress.");

            var remaining = batch.Identities.Where(item => !recorded.Remove(item.Publication.ResultId!)).ToArray();
            if (recorded.Count != 0) throw new InvalidDataException("Unexpected request attempt target.");
            return remaining.Length == 0 ? null : new HistoricalVerificationRequestBatch(requestId,
                batch.RequestedByUserId, batch.RequestedAtUtc, batch.Mode, remaining);
        }

        public async Task<VerificationBatchExecution> ExecuteNextBatchAsync(CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
                throw new InvalidOperationException("The verification claim is busy.");
            try
            {
                var first = _nextOrdinal ?? throw new InvalidOperationException("No further batch on this claim.");
                await EnsureRunningAsync(token);
                var selection = await new SqlServerHistoricalVerificationRequestReader(source)
                    .ReadBatchAsync(requestId, first, token);
                var remaining = await RemainingAsync(selection, token);
                _nextOrdinal = null;
                IReadOnlyList<HistoricalVerificationAttempt> attempts;
                if (remaining is null)
                {
                    await EnsureRunningAsync(token);
                    attempts = Array.Empty<HistoricalVerificationAttempt>();
                }
                else
                {
                    attempts = await new SqlServerHistoricalVerificationExecutor(source)
                        .ExecuteRequestedAsync(remaining, connection, claimNumber, EnsureRunningAsync, token);
                }
                _nextOrdinal = selection.NextTargetOrdinal;
                return new VerificationBatchExecution(selection, attempts);
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        }

        public Task<VerificationProgress> ReadAsync(CancellationToken token = default) =>
            ApplyAsync(connection, requestId, ActionKind.Read, null, token, requireOwner: true);

        public Task<VerificationProgress> CompleteAsync(CancellationToken token = default) =>
            FinalizeAsync(ActionKind.Complete, token);

        public Task<VerificationProgress> FailAsync(CancellationToken token = default) =>
            FinalizeAsync(ActionKind.Fail, token);

        public Task<VerificationProgress> AcknowledgeCancellationAsync(CancellationToken token = default) =>
            FinalizeAsync(ActionKind.Acknowledge, token);

        private async Task<VerificationProgress> FinalizeAsync(ActionKind action, CancellationToken token)
        {
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
                throw new InvalidOperationException("The verification claim is busy.");
            try
            {
                return await ApplyAsync(connection, requestId, action, null, token);
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        }

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }

    private static async Task<VerificationProgress> ApplyAsync(SqlConnection connection, Guid requestId,
        ActionKind action, Guid? actor, CancellationToken token, bool requireOwner = false)
    {
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = requestId;
        if (requireOwner || action is not (ActionKind.Read or ActionKind.Cancel))
        {
            command.CommandText = "SELECT APPLOCK_MODE('public', @resource, 'Session');";
            command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = Resource(requestId);
            if (await command.ExecuteScalarAsync(token) is not "Exclusive")
                throw new InvalidOperationException("Request ownership lost.");
        }

        // Serialize the first event as well as subsequent transitions on the same immutable row.
        command.CommandText = """
            SELECT TargetCount FROM dbo.HistoricalVerificationRequest WITH (UPDLOCK, HOLDLOCK)
            WHERE RequestId=@id;
            """;
        if (await command.ExecuteScalarAsync(token) is not int expected)
            throw new KeyNotFoundException("Unknown verification request.");
        if (action == ActionKind.Claim)
        {
            command.CommandText = "SELECT COUNT_BIG(*) FROM dbo.HistoricalVerificationTarget WHERE RequestId=@id;";
            if ((long)(await command.ExecuteScalarAsync(token))! != expected)
                throw new InvalidOperationException("Incomplete verification request.");
        }
        command.CommandText = """
            SELECT TOP (1) EventNumber, ExecutionState, CancellationUserId
            FROM dbo.HistoricalVerificationLifecycle WHERE RequestId=@id ORDER BY EventNumber DESC;
            """;
        VerificationProgress current = default;
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            if (await reader.ReadAsync(token))
            {
                var state = (VerificationExecutionState)reader.GetByte(1);
                Guid? cancelledBy = reader.IsDBNull(2) ? null : reader.GetGuid(2);
                if (!Enum.IsDefined(state) || state == VerificationExecutionState.Queued ||
                    (state is VerificationExecutionState.Cancelled or VerificationExecutionState.CancellationRequested) != cancelledBy.HasValue)
                    throw new InvalidOperationException("Invalid verification lifecycle event.");
                current = new(reader.GetInt32(0), state, cancelledBy);
            }
        }

        var next = Transition(current.State, action);
        if (next.HasValue)
        {
            current = new(checked(current.EventNumber + 1), next.Value, actor ?? current.CancellationUserId);
            command.CommandText = """
                INSERT dbo.HistoricalVerificationLifecycle
                    (RequestId, EventNumber, ExecutionState, RecordedAtUtc, CancellationUserId)
                VALUES (@id, @number, @state, SYSUTCDATETIME(), @actor);
                """;
            command.Parameters.Add("@number", SqlDbType.Int).Value = current.EventNumber;
            command.Parameters.Add("@state", SqlDbType.TinyInt).Value = (byte)current.State;
            command.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value =
                (object?)current.CancellationUserId ?? DBNull.Value;
            await command.ExecuteNonQueryAsync(token);
        }
        await transaction.CommitAsync(token);
        return current;
    }

    private static VerificationExecutionState? Transition(VerificationExecutionState state, ActionKind action)
    {
        // Cancellation wins if recorded before finalization. A new owner can acknowledge
        // an interrupted cancellation, but must never resume that request's work.
        return (state, action) switch
        {
            (_, ActionKind.Read) => null,
            (VerificationExecutionState.Queued, ActionKind.Cancel) => VerificationExecutionState.Cancelled,
            (VerificationExecutionState.Running, ActionKind.Cancel) => VerificationExecutionState.CancellationRequested,
            (_, ActionKind.Cancel) => null,
            (VerificationExecutionState.Queued or VerificationExecutionState.Running, ActionKind.Claim) =>
                VerificationExecutionState.Running,
            (VerificationExecutionState.CancellationRequested, _) => VerificationExecutionState.Cancelled,
            (_, ActionKind.Claim) => null,
            (VerificationExecutionState.Running, ActionKind.Complete) => VerificationExecutionState.Completed,
            (VerificationExecutionState.Running, ActionKind.Fail) => VerificationExecutionState.Failed,
            _ => throw new InvalidOperationException("Invalid verification request transition.")
        };
    }
}
