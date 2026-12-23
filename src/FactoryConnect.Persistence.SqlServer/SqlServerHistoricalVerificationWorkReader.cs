using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Discovers pending archived results; does not reserve or verify work.</summary>
public sealed class SqlServerHistoricalVerificationWorkReader(string connectionString)
{
    public async Task<IReadOnlyList<HistoricalVerificationIdentity>> ReadPendingAsync(
        string verificationContract, int maximumCount, CancellationToken cancellationToken = default)
        => await ReadCoreAsync(verificationContract, maximumCount, null, cancellationToken);

    /// <summary>Discovers eligible work at an explicit UTC evaluation time without reserving it.</summary>
    public async Task<IReadOnlyList<HistoricalVerificationIdentity>> ReadEligibleAsync(
        string verificationContract, int maximumCount, DateTimeOffset evaluationTime,
        CancellationToken cancellationToken = default)
        => await ReadCoreAsync(verificationContract, maximumCount, evaluationTime.ToUniversalTime(), cancellationToken);

    private async Task<IReadOnlyList<HistoricalVerificationIdentity>> ReadCoreAsync(
        string verificationContract, int maximumCount, DateTimeOffset? evaluationTime,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumCount, 128);
        var contract = SqlServerHistoricalVerificationAttemptStore.EncodeContract(verificationContract);
        cancellationToken.ThrowIfCancellationRequested();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Keep the ordered key selection separate from wide archive/authority metadata.
        // Pending discovery remains revision-ordered, irrespective of retry eligibility.
        // Exact correlated attempt probes must seek the existing ResultId/contract index:
        // a nested-loop clustered scan of attempts for each archive row is quadratic.
        command.CommandText = """
            SET NOCOUNT ON;
            SELECT TOP (@limit) r.ResultId, r.OperationalMetricProjectionProcessorRowId,
                r.SourceRevisionPosition, CAST(0 AS int) AS RetryPriority,
                CAST(NULL AS datetimeoffset(7)) AS RetryCompletedAtUtc
            INTO #VerificationCandidates
            FROM dbo.OperationalMetricPublicationResultArchive r
                WITH (INDEX(IX_OMPRA_VerificationDiscovery))
            WHERE NOT EXISTS (SELECT 1 FROM dbo.OperationalMetricVerificationAttempt a
                WITH (FORCESEEK (IX_OMVA_ResultContract (ResultId, VerificationContractKey)))
                WHERE a.ResultId=r.ResultId AND a.VerificationContractKey=@contract
                  AND DATALENGTH(a.VerificationContractKey)=DATALENGTH(@contract)
                  AND a.Outcome IN (1,2))
            ORDER BY r.OperationalMetricProjectionProcessorRowId, r.SourceRevisionPosition, r.ResultId
            OPTION (RECOMPILE);
            """;
        if (evaluationTime.HasValue)
        {
            if (evaluationTime.Value < DateTimeOffset.MinValue.AddHours(1))
                throw new ArgumentOutOfRangeException(nameof(evaluationTime));

            // Never-attempted results always precede retries. When this fills the page,
            // do not reconstruct latest attempts or sort retry candidates at all.
            command.CommandText = """
                SET NOCOUNT ON;
                SELECT TOP (@limit) r.ResultId, r.OperationalMetricProjectionProcessorRowId,
                    r.SourceRevisionPosition, CAST(0 AS int) AS RetryPriority,
                    CAST(NULL AS datetimeoffset(7)) AS RetryCompletedAtUtc
                INTO #VerificationCandidates
                FROM dbo.OperationalMetricPublicationResultArchive r
                    WITH (INDEX(IX_OMPRA_VerificationDiscovery))
                WHERE NOT EXISTS (SELECT 1 FROM dbo.OperationalMetricVerificationAttempt a
                    WITH (FORCESEEK (IX_OMVA_ResultContract (ResultId, VerificationContractKey)))
                    WHERE a.ResultId=r.ResultId AND a.VerificationContractKey=@contract
                      AND DATALENGTH(a.VerificationContractKey)=DATALENGTH(@contract))
                ORDER BY r.OperationalMetricProjectionProcessorRowId, r.SourceRevisionPosition, r.ResultId
                OPTION (RECOMPILE);

                DECLARE @remaining int = @limit - @@ROWCOUNT;
                IF @remaining > 0
                BEGIN
                    -- Only attempted, nonterminal identities can be retry candidates.
                    -- A terminal outcome anywhere in the exact contract remains sticky.
                    INSERT #VerificationCandidates
                        (ResultId, OperationalMetricProjectionProcessorRowId, SourceRevisionPosition,
                         RetryPriority, RetryCompletedAtUtc)
                    SELECT TOP (@remaining) r.ResultId, r.OperationalMetricProjectionProcessorRowId,
                        r.SourceRevisionPosition, 1, latest.CompletedAtUtc
                    FROM (SELECT DISTINCT a.ResultId
                          FROM dbo.OperationalMetricVerificationAttempt a
                          WHERE a.VerificationContractKey=@contract
                            AND DATALENGTH(a.VerificationContractKey)=DATALENGTH(@contract)
                            AND a.Outcome IN (3,4,5,6)) attempted
                    JOIN dbo.OperationalMetricPublicationResultArchive r ON r.ResultId=attempted.ResultId
                    CROSS APPLY (SELECT TOP (1) a.CompletedAtUtc, a.Outcome
                        FROM dbo.OperationalMetricVerificationAttempt a
                        WITH (FORCESEEK (IX_OMVA_ResultContract (ResultId, VerificationContractKey)))
                        WHERE a.ResultId=r.ResultId AND a.VerificationContractKey=@contract
                          AND DATALENGTH(a.VerificationContractKey)=DATALENGTH(@contract)
                        ORDER BY a.CompletedAtUtc DESC, a.AttemptId DESC) latest
                    WHERE NOT EXISTS (SELECT 1 FROM dbo.OperationalMetricVerificationAttempt a
                        WHERE a.ResultId=r.ResultId AND a.VerificationContractKey=@contract
                          AND DATALENGTH(a.VerificationContractKey)=DATALENGTH(@contract)
                          AND a.Outcome IN (1,2))
                    AND latest.CompletedAtUtc <= DATEADD(second,
                        CASE latest.Outcome WHEN 3 THEN -900 WHEN 4 THEN -3600
                            WHEN 5 THEN -60 WHEN 6 THEN -30 ELSE NULL END, @now)
                    ORDER BY latest.CompletedAtUtc, r.OperationalMetricProjectionProcessorRowId,
                        r.SourceRevisionPosition, r.ResultId
                    OPTION (RECOMPILE);
                END;
                """;
            command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = evaluationTime.Value;
            command.Parameters["@now"].Scale = 7;
        }
        // Both phases execute in the same serializable transaction and one SQL command.
        command.CommandText += """

            SELECT r.ResultId, p.ProcessorKey, ap.ProcessorKey,
                s.MachineId, s.StreamKey, r.SourceRevisionPosition,
                r.PublicationFormatVersion, r.EvaluationPolicyId, r.ConflictWitnessId
            FROM #VerificationCandidates c
            JOIN dbo.OperationalMetricPublicationResultArchive r ON r.ResultId=c.ResultId
            LEFT JOIN dbo.OperationalMetricProjectionProcessor p
              ON p.OperationalMetricProjectionProcessorRowId=r.OperationalMetricProjectionProcessorRowId
            LEFT JOIN dbo.MetricAggregationProcessor ap
              ON ap.MetricAggregationProcessorRowId=r.MetricAggregationProcessorRowId
            LEFT JOIN dbo.MetricInputStream s ON s.MetricInputStreamRowId=r.MetricInputStreamRowId
            ORDER BY c.RetryPriority, c.RetryCompletedAtUtc,
                c.OperationalMetricProjectionProcessorRowId, c.SourceRevisionPosition, c.ResultId;
            DROP TABLE #VerificationCandidates;
            """;
        command.Parameters.Add("@limit", SqlDbType.Int).Value = maximumCount;
        command.Parameters.Add("@contract", SqlDbType.VarBinary, 512).Value = contract;
        var pending = new List<HistoricalVerificationIdentity>(maximumCount);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                if (reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3) || reader.IsDBNull(4))
                    throw new MissingContainmentHistoricalAuthorityException("Pending result has missing identity authority.");
                pending.Add(new HistoricalVerificationIdentity(new(reader.GetString(1)),
                    new(new MetricAggregationProcessorId(reader.GetString(2)),
                        new MetricInputStreamId(new MachineId(reader.GetGuid(3)), reader.GetString(4)),
                        new MetricInputPosition(SqlServerUInt64.Materialize(reader.GetDecimal(5)))),
                    new(reader.GetInt16(6), reader.GetString(7), Convert.ToHexString((byte[])reader[0]),
                        reader.IsDBNull(8) ? null : Convert.ToHexString((byte[])reader[8])), verificationContract));
            }
            if (await reader.NextResultAsync(cancellationToken))
                throw new InvalidDataException("Unexpected historical verification discovery result set.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
        return pending;
    }
}
