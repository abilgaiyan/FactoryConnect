using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Single-consumer cursor. Only the lifecycle can grant ownership.</summary>
public sealed class SqlServerAdministratorVerificationDispatcher(string connectionString)
{
    private readonly SqlServerHistoricalVerificationRequestRunner _runner = new(connectionString);
    private Guid? _after;

    public async Task PollAsync(CancellationToken token)
    {
        var next = await DiscoverAsync(token);
        if (next.HasValue)
            await _runner.RunAsync(next.Value, token);
    }

    internal async Task<Guid?> DiscoverAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        // Limit the input before checking lifecycle history. Use SQL Server's GUID ordering
        // for both the seek and the cursor, including a possible all-zero first key.
        const string prefix = """
            SELECT page.RequestId, latest.ExecutionState
            FROM (
                SELECT TOP (32) RequestId FROM dbo.HistoricalVerificationRequest
            """;
        const string suffix = """
                ORDER BY RequestId
            ) page
            OUTER APPLY (
                SELECT TOP (1) ExecutionState FROM dbo.HistoricalVerificationLifecycle
                WHERE RequestId=page.RequestId ORDER BY EventNumber DESC
            ) latest
            ORDER BY page.RequestId;
            """;
        command.CommandText = _after.HasValue ? prefix + " WHERE RequestId > @after " + suffix : prefix + " " + suffix;
        if (_after is Guid after)
            command.Parameters.Add("@after", SqlDbType.UniqueIdentifier).Value = after;
        await using var reader = await command.ExecuteReaderAsync(token);
        var count = 0;
        while (await reader.ReadAsync(token))
        {
            count++;
            var id = reader.GetGuid(0);
            _after = id;
            if (reader.IsDBNull(1) || reader.GetByte(1) is 1 or 2)
                return id;
        }
        if (count < 32) _after = null;
        return null;
    }
}
