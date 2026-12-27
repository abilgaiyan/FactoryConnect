using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

internal sealed record ResolvedVerificationBatch(HistoricalVerificationRequestBatch Batch,
    int BatchOrdinal, int FirstTargetOrdinal, int? NextTargetOrdinal);

/// <summary>
/// Reads the immutable selection only. Callers start at zero and follow NextTargetOrdinal.
/// This does not claim work, determine eligibility or confer verified status.
/// </summary>
internal sealed class SqlServerHistoricalVerificationRequestReader(string connectionString)
{
    public async Task<ResolvedVerificationBatch> ReadBatchAsync(Guid requestId, int firstTargetOrdinal,
        CancellationToken cancellationToken = default)
    {
        if (requestId == Guid.Empty) throw new ArgumentException("Request ID is required.", nameof(requestId));
        ArgumentOutOfRangeException.ThrowIfNegative(firstTargetOrdinal);
        cancellationToken.ThrowIfCancellationRequested();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // One preceding ordinal proves the boundary. One lookahead distinguishes a full
        // 128-result batch from a malformed longer batch without loading the whole request.
        command.CommandText = """
            SELECT h.RequestedByUserId, h.RequestedAtUtc, h.RequestMode, h.VerificationContractKey,
                   h.TargetCount, previous.BatchOrdinal
            FROM dbo.HistoricalVerificationRequest h
            LEFT JOIN dbo.HistoricalVerificationTarget previous
              ON previous.RequestId=h.RequestId AND previous.TargetOrdinal=@first-1
            WHERE h.RequestId=@id;

            SELECT TOP (@limit) TargetOrdinal, BatchOrdinal
            FROM dbo.HistoricalVerificationTarget
            WHERE RequestId=@id AND TargetOrdinal>=@first
            ORDER BY TargetOrdinal;
            """;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = requestId;
        command.Parameters.Add("@first", SqlDbType.Int).Value = firstTargetOrdinal;
        command.Parameters.Add("@limit", SqlDbType.Int).Value = HistoricalVerificationBatch.MaximumCount + 1;
        Guid actor;
        DateTimeOffset requestedAt;
        HistoricalVerificationRequestMode mode;
        int total, batchOrdinal;
        var count = 0;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new KeyNotFoundException("Unknown verification request.");
            actor = reader.GetGuid(0);
            requestedAt = reader.GetDateTimeOffset(1);
            mode = (HistoricalVerificationRequestMode)reader.GetByte(2);
            var contract = SqlServerHistoricalVerificationAttemptStore.EncodeContract(
                HistoricalVerificationBatch.VerificationContract);
            if (!contract.SequenceEqual((byte[])reader[3]))
                throw new InvalidDataException("Unsupported stored verification contract.");
            total = reader.GetInt32(4);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(firstTargetOrdinal, total);
            if (firstTargetOrdinal != 0 && reader.IsDBNull(5))
                throw new InvalidDataException("Missing preceding verification target.");
            batchOrdinal = firstTargetOrdinal == 0 ? 0 : checked(reader.GetInt32(5) + 1);
            if (!await reader.NextResultAsync(cancellationToken))
                throw new InvalidDataException("Missing verification target list.");
            var hasNext = false;
            while (await reader.ReadAsync(cancellationToken))
            {
                var ordinal = reader.GetInt32(0);
                var batch = reader.GetInt32(1);
                if (ordinal != firstTargetOrdinal + count || ordinal >= total)
                    throw new InvalidDataException("Non-contiguous verification targets.");
                if (batch != batchOrdinal)
                {
                    if (count == 0 || batch != batchOrdinal + 1)
                        throw new InvalidDataException("Invalid verification batch boundary.");
                    hasNext = true;
                    break;
                }
                if (++count > HistoricalVerificationBatch.MaximumCount)
                    throw new InvalidDataException("Oversized verification batch.");
            }
            if (count == 0 || (!hasNext && firstTargetOrdinal + count != total))
                throw new InvalidDataException("Incomplete verification batch.");
        }

        var targets = await SqlServerHistoricalVerificationAttemptStore.ResolveTargetsAsync(
            connection, transaction, requestId, firstTargetOrdinal, count, cancellationToken);
        var batchRequest = new HistoricalVerificationRequestBatch(requestId, actor, requestedAt, mode, targets);
        var next = checked(firstTargetOrdinal + count);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
        return new(batchRequest, batchOrdinal, firstTargetOrdinal, next == total ? null : next);
    }
}
