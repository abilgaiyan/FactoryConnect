using System.Buffers.Binary;
using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

internal readonly record struct VerificationRequestClaim(Guid RequestId, int Number);

public sealed class SqlServerHistoricalVerificationAttemptStore(string connectionString)
    : IHistoricalVerificationAttemptStore
{
    public async Task RecordAsync(HistoricalVerificationAttempt attempt,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await RecordOnConnectionAsync(connection, attempt, cancellationToken);
    }

    internal static Task RecordOnConnectionAsync(SqlConnection connection,
        HistoricalVerificationAttempt attempt, CancellationToken cancellationToken) =>
        RecordOnConnectionAsync(connection, attempt, null, cancellationToken);

    internal static async Task RecordOnConnectionAsync(SqlConnection connection,
        HistoricalVerificationAttempt attempt, VerificationRequestClaim? claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        cancellationToken.ThrowIfCancellationRequested();
        var identity = attempt.Identity;
        var contract = EncodeContract(identity.VerificationContract);
        var resultId = Convert.FromHexString(identity.Publication.ResultId!);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await RequireAuthorityAsync(connection, transaction, identity, resultId, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT ResultId, VerificationContractKey, StartedAtUtc, CompletedAtUtc, Outcome
            FROM dbo.OperationalMetricVerificationAttempt WITH (UPDLOCK,HOLDLOCK)
            WHERE AttemptId = @attempt;
            """;
        command.Parameters.Add("@attempt", SqlDbType.UniqueIdentifier).Value = attempt.AttemptId;
        bool exists;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            exists = await reader.ReadAsync(cancellationToken);
            if (exists &&
                (!((byte[])reader[0]).AsSpan().SequenceEqual(resultId) ||
                 !((byte[])reader[1]).AsSpan().SequenceEqual(contract) ||
                 reader.GetDateTimeOffset(2) != attempt.StartedAt ||
                 reader.GetDateTimeOffset(3) != attempt.CompletedAt ||
                 reader.GetByte(4) != (byte)attempt.Outcome))
                throw new InvalidOperationException("Verification attempt identity already binds different content.");
        }
        if (!exists)
        {
            command.CommandText = """
                INSERT dbo.OperationalMetricVerificationAttempt
                    (AttemptId, ResultId, VerificationContractKey, StartedAtUtc, CompletedAtUtc, Outcome)
                VALUES (@attempt, @result, @contract, @started, @completed, @outcome);
                """;
            AddIdentityParameters(command, resultId, contract);
            command.Parameters.Add("@started", SqlDbType.DateTimeOffset).Value = attempt.StartedAt;
            command.Parameters["@started"].Scale = 7;
            command.Parameters.Add("@completed", SqlDbType.DateTimeOffset).Value = attempt.CompletedAt;
            command.Parameters["@completed"].Scale = 7;
            command.Parameters.Add("@outcome", SqlDbType.TinyInt).Value = (byte)attempt.Outcome;
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("Verification attempt was not inserted.");
        }
        if (claim is { } request)
            await BindRequestAsync(connection, transaction, request, attempt.AttemptId, resultId, exists, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task BindRequestAsync(SqlConnection connection, SqlTransaction transaction,
        VerificationRequestClaim claim, Guid attemptId, byte[] resultId, bool exists, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.Add("@attempt", SqlDbType.UniqueIdentifier).Value = attemptId;
        command.Parameters.Add("@request", SqlDbType.UniqueIdentifier).Value = claim.RequestId;
        command.Parameters.Add("@claim", SqlDbType.Int).Value = claim.Number;
        command.Parameters.Add("@result", SqlDbType.Binary, 32).Value = resultId;
        if (exists)
        {
            // An idempotent retry can only confirm a link. Never adopt a prior attempt.
            command.CommandText = """
                SELECT COUNT(*) FROM dbo.HistoricalVerificationRequestAttempt
                WHERE AttemptId=@attempt AND RequestId=@request AND ResultId=@result AND ClaimNumber=@claim;
                """;
            if ((int)(await command.ExecuteScalarAsync(token))! != 1)
                throw new InvalidOperationException("Existing attempt does not belong to this request claim.");
            return;
        }

        // Retain the outcome of work already in flight when cancellation was recorded.
        // A terminal state, a replacement claim or a lost session cannot publish progress.
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value =
            SqlServerHistoricalVerificationLifecycle.Resource(claim.RequestId);
        command.CommandText = """
            INSERT dbo.HistoricalVerificationRequestAttempt (RequestId, ResultId, ClaimNumber, AttemptId)
            SELECT @request, @result, @claim, @attempt
            FROM (SELECT TOP (1) EventNumber, ExecutionState
                  FROM dbo.HistoricalVerificationLifecycle
                  WHERE RequestId=@request ORDER BY EventNumber DESC) latest
            WHERE APPLOCK_MODE('public', @resource, 'Session')='Exclusive'
              AND ((latest.EventNumber=@claim AND latest.ExecutionState=1)
                OR (latest.EventNumber-1=@claim AND latest.ExecutionState=2));
            SELECT @@ROWCOUNT;
            """;
        if ((int)(await command.ExecuteScalarAsync(token))! != 1)
            throw new InvalidOperationException("Request ownership lost while recording verification progress.");
    }

    public async Task<HistoricalVerificationStatus> ReadStatusAsync(HistoricalVerificationIdentity identity,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        cancellationToken.ThrowIfCancellationRequested();
        var contract = EncodeContract(identity.VerificationContract);
        var resultId = Convert.FromHexString(identity.Publication.ResultId!);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await RequireAuthorityAsync(connection, transaction, identity, resultId, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT CASE
                WHEN EXISTS (SELECT 1 FROM dbo.OperationalMetricVerificationAttempt
                    WHERE ResultId = @result AND VerificationContractKey = @contract
                      AND DATALENGTH(VerificationContractKey) = DATALENGTH(@contract)
                      AND Outcome = 2) THEN 2
                WHEN EXISTS (SELECT 1 FROM dbo.OperationalMetricVerificationAttempt
                    WHERE ResultId = @result AND VerificationContractKey = @contract
                      AND DATALENGTH(VerificationContractKey) = DATALENGTH(@contract)
                      AND Outcome = 1) THEN 1
                ELSE 0 END;
            """;
        AddIdentityParameters(command, resultId, contract);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        var status = value switch
        {
            0 => HistoricalVerificationStatus.Pending,
            1 => HistoricalVerificationStatus.Verified,
            2 => HistoricalVerificationStatus.Invalid,
            _ => throw new InvalidOperationException("Unexpected verification status.")
        };
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
        return status;
    }

    internal static async Task RequireAuthorityAsync(SqlConnection connection, SqlTransaction transaction,
        HistoricalVerificationIdentity identity, byte[] resultId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = AuthorityColumns + AuthorityJoins + " WHERE r.ResultId = @result;";
        command.Parameters.Add("@result", SqlDbType.Binary, 32).Value = resultId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new MissingContainmentHistoricalAuthorityException("Verification requires an existing archived result.");
        MatchAuthority(reader, identity);
    }

    // Same exact archive binding used by the individual attempt store. The caller
    // owns the stable transaction and the publication membership gate.
    internal static async Task<Dictionary<HistoricalVerificationIdentity, HistoricalVerificationStatus>> ReadBoundStatusesAsync(
        SqlConnection connection, SqlTransaction transaction, IReadOnlyList<HistoricalVerificationIdentity> identities,
        string verificationContract, CancellationToken token)
    {
        SqlContainmentHistoricalContributionReader.RequireStableTransaction(connection, transaction);
        token.ThrowIfCancellationRequested();
        var contract = EncodeContract(verificationContract);
        var output = new Dictionary<HistoricalVerificationIdentity, HistoricalVerificationStatus>();
        foreach (var chunk in identities.Distinct().Chunk(128))
        {
            token.ThrowIfCancellationRequested();
            if (chunk.Any(identity => identity.VerificationContract != verificationContract))
                throw new ArgumentException("Verification contracts must match exactly.", nameof(identities));
            var requested = chunk.ToDictionary(identity => identity.Publication.ResultId!, StringComparer.Ordinal);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.Add("@contract", SqlDbType.VarBinary, 512).Value = contract;
            var names = new string[chunk.Length];
            for (var index = 0; index < chunk.Length; index++)
            {
                var name = "@result" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                names[index] = name;
                command.Parameters.Add(name, SqlDbType.Binary, 32).Value =
                    Convert.FromHexString(chunk[index].Publication.ResultId!);
            }
            command.CommandText = AuthorityColumns + ", r.ResultId, COALESCE(a.Status, 0)" + AuthorityJoins + " " + """
                OUTER APPLY (SELECT MAX(CASE WHEN v.Outcome=2 THEN 2 WHEN v.Outcome=1 THEN 1 ELSE 0 END) AS Status
                    FROM dbo.OperationalMetricVerificationAttempt v
                    WHERE v.ResultId=r.ResultId AND v.VerificationContractKey=@contract
                      AND DATALENGTH(v.VerificationContractKey)=DATALENGTH(@contract)
                      AND v.Outcome IN (1,2)) a
                WHERE r.ResultId IN (
                """ + string.Join(",", names) + ");";
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var digest = Convert.ToHexString((byte[])reader[13]);
                if (!requested.Remove(digest, out var identity))
                    throw new ContainmentHistoricalIntegrityException("Unexpected verification status identity.");
                MatchAuthority(reader, identity);
                var status = reader.GetInt32(14) switch
                {
                    0 => HistoricalVerificationStatus.Pending,
                    1 => HistoricalVerificationStatus.Verified,
                    2 => HistoricalVerificationStatus.Invalid,
                    _ => throw new InvalidOperationException("Unexpected verification status.")
                };
                output.Add(identity, status);
            }
            if (requested.Count != 0)
                throw new MissingContainmentHistoricalAuthorityException("Verification requires an existing archived result.");
        }
        token.ThrowIfCancellationRequested();
        return output;
    }

    private const string AuthorityColumns = """
            SELECT p.ProcessorKey, p.ProcessorKeyBinary, p.PublicationFormatVersion, p.EvaluationPolicyId,
                   ap.ProcessorKey, ap.ProcessorKeyBinary, s.MachineId, s.StreamKey, s.StreamKeyBinary,
                   r.SourceRevisionPosition, r.PublicationFormatVersion, r.EvaluationPolicyId, r.ConflictWitnessId
            """;

    private const string AuthorityJoins = """

            FROM dbo.OperationalMetricPublicationResultArchive r
            JOIN dbo.OperationalMetricProjectionProcessor p
              ON p.OperationalMetricProjectionProcessorRowId = r.OperationalMetricProjectionProcessorRowId
             AND p.MetricAggregationProcessorRowId = r.MetricAggregationProcessorRowId
             AND p.MetricInputStreamRowId = r.MetricInputStreamRowId
            JOIN dbo.MetricAggregationProcessor ap
              ON ap.MetricAggregationProcessorRowId = r.MetricAggregationProcessorRowId
             AND ap.MetricInputStreamRowId = r.MetricInputStreamRowId
            JOIN dbo.MetricInputStream s ON s.MetricInputStreamRowId = r.MetricInputStreamRowId
            """;

    // Use the same archive joins and binary-key checks as attempt persistence.
    // The ordinal range is fixed by the request reader in the same transaction.
    internal static async Task<IReadOnlyList<HistoricalVerificationIdentity>> ResolveTargetsAsync(
        SqlConnection connection, SqlTransaction transaction, Guid requestId, int first, int count,
        CancellationToken token)
    {
        SqlContainmentHistoricalContributionReader.RequireStableTransaction(connection, transaction);
        if (count is < 1 or > HistoricalVerificationBatch.MaximumCount)
            throw new ArgumentOutOfRangeException(nameof(count));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = AuthorityColumns + ", r.ResultId, t.TargetOrdinal" + AuthorityJoins + " " + """
            JOIN dbo.HistoricalVerificationTarget t ON t.ResultId=r.ResultId
            WHERE t.RequestId=@id AND t.TargetOrdinal>=@first AND t.TargetOrdinal<@end
            ORDER BY t.TargetOrdinal;
            """;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = requestId;
        command.Parameters.Add("@first", SqlDbType.Int).Value = first;
        command.Parameters.Add("@end", SqlDbType.Int).Value = checked(first + count);
        var targets = new List<HistoricalVerificationIdentity>(count);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            if (reader.GetInt32(14) != first + targets.Count)
                throw new MissingContainmentHistoricalAuthorityException("Missing ordered verification target.");
            targets.Add(ReadArchiveIdentity(reader));
        }
        if (targets.Count != count)
            throw new MissingContainmentHistoricalAuthorityException("Incomplete archived verification targets.");
        return targets;
    }

    internal static async Task<HistoricalVerificationIdentity> ResolveSubmissionAsync(
        SqlConnection connection, Guid machineId, byte[] resultId, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = AuthorityColumns + ", r.ResultId" + AuthorityJoins +
            " WHERE r.ResultId=@result AND s.MachineId=@machine;";
        command.Parameters.Add("@result", SqlDbType.Binary, 32).Value = resultId;
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId;
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            throw new KeyNotFoundException("Archived verification target unavailable.");
        var identity = ReadArchiveIdentity(reader);
        if (await reader.ReadAsync(token))
            throw new InvalidDataException("Ambiguous verification target.");
        return identity;
    }

    private static HistoricalVerificationIdentity ReadArchiveIdentity(SqlDataReader reader)
    {
        var identity = new HistoricalVerificationIdentity(new(reader.GetString(0)),
            new(new MetricAggregationProcessorId(reader.GetString(4)),
                new MetricInputStreamId(new MachineId(reader.GetGuid(6)), reader.GetString(7)),
                new MetricInputPosition(SqlServerUInt64.Materialize(reader.GetDecimal(9)))),
            new(reader.GetInt16(10), reader.GetString(11), Convert.ToHexString((byte[])reader[13]),
                reader.IsDBNull(12) ? null : Convert.ToHexString((byte[])reader[12])),
            HistoricalVerificationBatch.VerificationContract);
        MatchAuthority(reader, identity);
        return identity;
    }

    private static void MatchAuthority(SqlDataReader reader, HistoricalVerificationIdentity identity)
    {
        var cut = identity.SourceCut;
        var publication = identity.Publication;
        var witness = reader.IsDBNull(12) ? null : Convert.ToHexString((byte[])reader[12]);
        if (reader.GetString(0) != identity.ProcessorId.Value ||
            !((byte[])reader[1]).AsSpan().SequenceEqual(StringOrderKeyV2Codec.Encode(identity.ProcessorId.Value)) ||
            reader.GetInt16(2) != publication.PublicationFormatVersion || reader.IsDBNull(3) ||
            reader.GetString(3) != publication.EvaluationPolicyId ||
            reader.GetString(4) != cut.ProcessorId.Value ||
            !((byte[])reader[5]).AsSpan().SequenceEqual(OrdinalStringKeyCodec.Encode(cut.ProcessorId.Value)) ||
            reader.GetGuid(6) != cut.StreamId.MachineId.Value || reader.GetString(7) != cut.StreamId.StreamKey ||
            !((byte[])reader[8]).AsSpan().SequenceEqual(OrdinalStringKeyCodec.Encode(cut.StreamId.StreamKey)) ||
            SqlServerUInt64.Materialize(reader.GetDecimal(9)) != cut.Position.Value ||
            reader.GetInt16(10) != publication.PublicationFormatVersion ||
            reader.GetString(11) != publication.EvaluationPolicyId || witness != publication.ConflictWitnessId)
            throw new ContainmentHistoricalIntegrityException("Archived result contradicts the exact verification identity.");
    }

    private static void AddIdentityParameters(SqlCommand command, byte[] resultId, byte[] contract)
    {
        command.Parameters.Add("@result", SqlDbType.Binary, 32).Value = resultId;
        command.Parameters.Add("@contract", SqlDbType.VarBinary, 512).Value = contract;
    }

    internal static byte[] EncodeContract(string contract)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contract);
        if (contract.Length > 256)
            throw new ArgumentException("Verification contract exceeds 256 UTF-16 code units.", nameof(contract));
        var bytes = new byte[contract.Length * 2];
        for (var index = 0; index < contract.Length; index++)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 2, 2), contract[index]);
        return bytes;
    }
}
