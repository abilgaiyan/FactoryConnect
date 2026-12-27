using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record VerificationAttemptSummary(
    HistoricalVerificationOutcome Outcome, long AttemptCount, DateTimeOffset LatestCompletionUtc);

/// <summary>
/// Database-wide completed attempts across all contracts, including retries.
/// An absent outcome has no attempts in the window. These counts cannot establish
/// current result status, pending work, or worker health.
/// </summary>
public sealed class SqlServerHistoricalVerificationMonitor(string connectionString)
{
    public async Task<IReadOnlyList<VerificationAttemptSummary>> ReadAsync(
        DateTimeOffset fromInclusive, DateTimeOffset toExclusive,
        CancellationToken cancellationToken = default)
    {
        if (toExclusive <= fromInclusive || toExclusive - fromInclusive > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(toExclusive));

        cancellationToken.ThrowIfCancellationRequested();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Outcome, COUNT_BIG(*), MAX(CompletedAtUtc)
            FROM dbo.OperationalMetricVerificationAttempt
            WHERE CompletedAtUtc >= @from AND CompletedAtUtc < @until
            GROUP BY Outcome
            ORDER BY Outcome;
            """;
        command.Parameters.Add("@from", SqlDbType.DateTimeOffset).Value = fromInclusive.ToUniversalTime();
        command.Parameters.Add("@until", SqlDbType.DateTimeOffset).Value = toExclusive.ToUniversalTime();

        var summaries = new List<VerificationAttemptSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var outcome = (HistoricalVerificationOutcome)reader.GetByte(0);
            if (!Enum.IsDefined(outcome))
                throw new InvalidOperationException("Unknown historical verification outcome.");
            summaries.Add(new(outcome, reader.GetInt64(1), reader.GetDateTimeOffset(2)));
        }
        return summaries;
    }
}
