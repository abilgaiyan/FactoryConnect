using FactoryConnect.Core;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Edge;

public sealed class SqlObservationReadRetryPolicy(
    ILogger<DurableObservationProcessingWorker> logger) : IObservationReadRetryPolicy
{
    private static readonly Action<ILogger, Exception?> ProcessingSqlTimeout =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(2, nameof(ProcessingSqlTimeout)),
            "FactoryConnect observation processing encountered a transient SQL failure; retrying a read or reconciling a checkpoint.");

    public bool ShouldRetry(Exception exception) =>
        exception is SqlException sql && IsRetryableNumber(sql.Number);

    // Restrict retries to read timeouts, deadlocks and connection/transport failures.
    // SqlClient reports provider error 26 (instance location) as SQL number -1.
    // Other unlisted errors, including missing databases, schema and integrity errors, remain fatal.
    public static bool IsRetryableNumber(int number) =>
        number is -2 or -1 or 53 or 64 or 121 or 233 or 258 or 1205
            or 10053 or 10054 or 10060 or 10061 or 11001 or 18461;

    public Task DelayAsync(Exception exception, CancellationToken cancellationToken)
    {
        ProcessingSqlTimeout(logger, exception);
        return Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
    }
}
