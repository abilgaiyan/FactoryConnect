using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>
/// Persists one complete, server-resolved submission. Authorization and scope selection
/// belong to the caller. The archive owns the full identity behind each immutable result ID.
/// No verification is executed and no eligibility decision is made here.
/// </summary>
public sealed class SqlServerHistoricalVerificationRequestStore(string connectionString)
{
    // The HTTP contract covers exactly one archived result. Never authorize a whole
    // request from its first target when more batches or identities are present.
    public async Task<(string State, int EventNumber, bool? AttemptRecorded, string? AttemptOutcome)?>
        ReadOrCancelExactAsync(
            Guid requestId, Guid? cancellationActor, Func<Guid, Task<bool>> authorizeMachine,
            CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(authorizeMachine);
        var selection = await new SqlServerHistoricalVerificationRequestReader(connectionString)
            .ReadBatchAsync(requestId, 0, token);
        if (selection.NextTargetOrdinal.HasValue || selection.Batch.Identities.Count != 1)
            return null;
        var machine = selection.Batch.Identities[0].SourceCut.StreamId.MachineId.Value;
        if (!await authorizeMachine(machine)) return null;
        token.ThrowIfCancellationRequested();
        var lifecycle = new SqlServerHistoricalVerificationLifecycle(connectionString);
        var progress = cancellationActor is Guid actor
            ? await lifecycle.CancelAsync(requestId, actor, token)
            : await lifecycle.ReadAsync(requestId, token);
        // Only terminal events close the set of immutable links. A running request
        // can still persist an in-flight attempt after cancellation is requested.
        if (progress.State is not (VerificationExecutionState.Completed or VerificationExecutionState.Cancelled
            or VerificationExecutionState.Failed))
            return (progress.State.ToString(), progress.EventNumber, null, null);

        var target = selection.Batch.Identities[0];
        var outcome = await ReadLinkedOutcomeAsync(requestId, target, token);
        return (progress.State.ToString(), progress.EventNumber, outcome.HasValue, outcome?.ToString());
    }

    // Never substitute another request's attempt or the current status of the result.
    private async Task<HistoricalVerificationOutcome?> ReadLinkedOutcomeAsync(
        Guid requestId, HistoricalVerificationIdentity target, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (2) a.Outcome
            FROM dbo.HistoricalVerificationRequestAttempt l
            LEFT JOIN dbo.OperationalMetricVerificationAttempt a
              ON a.AttemptId=l.AttemptId AND a.ResultId=l.ResultId AND a.ResultId=@result
             AND a.VerificationContractKey=@contract
             AND DATALENGTH(a.VerificationContractKey)=DATALENGTH(@contract)
            WHERE l.RequestId=@id;
            """;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = requestId;
        command.Parameters.Add("@result", SqlDbType.Binary, 32).Value =
            Convert.FromHexString(target.Publication.ResultId!);
        command.Parameters.Add("@contract", SqlDbType.VarBinary, 512).Value =
            SqlServerHistoricalVerificationAttemptStore.EncodeContract(target.VerificationContract);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        if (reader.IsDBNull(0)) throw new InvalidDataException("Invalid request attempt binding.");
        var outcome = (HistoricalVerificationOutcome)reader.GetByte(0);
        if (!Enum.IsDefined(outcome) || await reader.ReadAsync(token))
            throw new InvalidDataException("Invalid or ambiguous request attempt outcome.");
        return outcome;
    }

    /// <returns>True for creation, false for an exact replay of the immutable submission.</returns>
    public Task<bool> SubmitAsync(IReadOnlyList<HistoricalVerificationRequestBatch> batches,
        CancellationToken cancellationToken = default) =>
        SubmitCoreAsync(batches, serverTimestamp: false, cancellationToken);

    /// <summary>
    /// Caller must authorize the administrator and machine. Resolve a single exact archived
    /// result, then revalidate its full identity in the serializable submission transaction.
    /// Only the original server timestamp survives a retry.
    /// </summary>
    public async Task<bool> SubmitArchivedResultAsync(Guid requestId, Guid administratorId, Guid machineId,
        string resultId, string verificationContract, HistoricalVerificationRequestMode mode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (requestId == Guid.Empty || administratorId == Guid.Empty || machineId == Guid.Empty)
            throw new ArgumentException("Request, administrator and machine IDs are required.");
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (verificationContract != HistoricalVerificationBatch.VerificationContract)
            throw new ArgumentException("Unsupported verification contract.", nameof(verificationContract));
        if (resultId is not { Length: 64 } || !resultId.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Expected a 32-byte hexadecimal result ID.", nameof(resultId));

        HistoricalVerificationIdentity target;
        await using (var connection = new SqlConnection(connectionString))
        {
            await connection.OpenAsync(cancellationToken);
            target = await SqlServerHistoricalVerificationAttemptStore.ResolveSubmissionAsync(
                connection, machineId, Convert.FromHexString(resultId), cancellationToken);
        }
        return await SubmitCoreAsync([new(requestId, administratorId, DateTimeOffset.UtcNow, mode, [target])],
            serverTimestamp: true, cancellationToken);
    }

    private async Task<bool> SubmitCoreAsync(IReadOnlyList<HistoricalVerificationRequestBatch> batches,
        bool serverTimestamp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batches);
        cancellationToken.ThrowIfCancellationRequested();
        var work = batches.ToArray();
        if (work.Length == 0) throw new ArgumentException("A request requires targets.", nameof(batches));
        var request = work[0];
        ArgumentNullException.ThrowIfNull(request);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var batch in work)
        {
            ArgumentNullException.ThrowIfNull(batch);
            if (batch.RequestId != request.RequestId || batch.RequestedByUserId != request.RequestedByUserId ||
                batch.RequestedAtUtc != request.RequestedAtUtc || batch.Mode != request.Mode ||
                batch.Identities.Any(target => !ids.Add(target.Publication.ResultId!)))
                throw new ArgumentException("Inconsistent submission or duplicate target.", nameof(batches));
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = request.RequestId;
        var contract = SqlServerHistoricalVerificationAttemptStore.EncodeContract(
            HistoricalVerificationBatch.VerificationContract);
        // Serialize submissions for this key, including when the key does not yet exist.
        command.CommandText = """
            SELECT RequestedByUserId, RequestedAtUtc, RequestMode, VerificationContractKey, TargetCount
            FROM dbo.HistoricalVerificationRequest WITH (UPDLOCK, HOLDLOCK) WHERE RequestId=@id;
            """;
        bool exists;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            exists = await reader.ReadAsync(cancellationToken);
            if (exists && (reader.GetGuid(0) != request.RequestedByUserId ||
                (!serverTimestamp && reader.GetDateTimeOffset(1) != request.RequestedAtUtc) || reader.GetByte(2) != (byte)request.Mode ||
                !contract.SequenceEqual((byte[])reader[3]) || reader.GetInt32(4) != ids.Count))
                throw Conflict();
        }

        if (exists)
        {
            command.CommandText = """
                SELECT TargetOrdinal, BatchOrdinal, ResultId FROM dbo.HistoricalVerificationTarget
                WHERE RequestId=@id ORDER BY TargetOrdinal;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var ordinal = 0;
            for (var i = 0; i < work.Length; i++)
            {
                foreach (var identity in work[i].Identities)
                {
                    if (!await reader.ReadAsync(cancellationToken) || reader.GetInt32(0) != ordinal++ ||
                        reader.GetInt32(1) != i || Convert.ToHexString((byte[])reader[2]) != identity.Publication.ResultId)
                        throw Conflict();
                }
            }
            if (await reader.ReadAsync(cancellationToken)) throw Conflict();
        }
        else
        {
            command.CommandText = """
                INSERT dbo.HistoricalVerificationRequest
                    (RequestId, RequestedByUserId, RequestedAtUtc, RequestMode, VerificationContractKey, TargetCount)
                VALUES (@id, @user, @at, @mode, @key, @count);
                """;
            command.Parameters.Add("@user", SqlDbType.UniqueIdentifier).Value = request.RequestedByUserId;
            command.Parameters.Add("@at", SqlDbType.DateTimeOffset).Value = request.RequestedAtUtc;
            command.Parameters["@at"].Scale = 7;
            command.Parameters.Add("@mode", SqlDbType.TinyInt).Value = (byte)request.Mode;
            command.Parameters.Add("@key", SqlDbType.VarBinary, 512).Value = contract;
            command.Parameters.Add("@count", SqlDbType.Int).Value = ids.Count;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var offset = 0;
        for (var i = 0; i < work.Length; i++)
        {
            var targets = work[i].Identities;
            // Validate the complete archive binding even on replay. Status may have changed.
            _ = await SqlServerHistoricalVerificationAttemptStore.ReadBoundStatusesAsync(
                connection, transaction, targets, HistoricalVerificationBatch.VerificationContract, cancellationToken);
            if (exists) continue;
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = request.RequestId;
            insert.Parameters.Add("@count", SqlDbType.Int).Value = ids.Count;
            insert.Parameters.Add("@batch", SqlDbType.Int).Value = i;
            var values = new string[targets.Count];
            for (var j = 0; j < targets.Count; j++)
            {
                var name = FormattableString.Invariant($"@r{j}");
                insert.Parameters.Add(name, SqlDbType.Binary, 32).Value =
                    Convert.FromHexString(targets[j].Publication.ResultId!);
                values[j] = FormattableString.Invariant($"(@id,@count,{offset + j},@batch,{name})");
            }
            insert.CommandText = "INSERT dbo.HistoricalVerificationTarget " +
                "(RequestId,TargetCount,TargetOrdinal,BatchOrdinal,ResultId) VALUES " + string.Join(",", values) + ";";
            await insert.ExecuteNonQueryAsync(cancellationToken);
            offset += targets.Count;
        }
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
        return !exists;
    }

    private static readonly object ConflictKey = new();

    public static bool IsConflict(InvalidOperationException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Data.Contains(ConflictKey);
    }

    private static InvalidOperationException Conflict() =>
        new("Verification request ID is already bound to a different or incomplete submission.") { Data = { [ConflictKey] = true } };
}
