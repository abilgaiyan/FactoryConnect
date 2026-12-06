using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

internal sealed class SqlServerDowntimeContextReader(string connectionString)
{
    internal async Task<IReadOnlyList<ContextualizedActivityInterval>?> ReadAsync(
        IReadOnlyList<PositionedMetricInputFact> facts, CancellationToken cancellationToken)
    {
        if (facts.Any(x => x.Fact.SourceContextualizedActivityIntervalId is null)) return null;
        var ids = facts.Select(x => x.Fact.SourceContextualizedActivityIntervalId!.Value).Distinct().ToArray();
        var result = new List<ContextualizedActivityInterval>();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        foreach (var id in ids)
        {
            var binary = OrdinalStringKeyCodec.Encode(id.Value);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT IdentityBinary, PayloadHash, Payload FROM dbo.ContextualizedActivityOutput WHERE IdentityHash = @Hash;";
            command.Parameters.Add("@Hash",SqlDbType.Binary,32).Value = SHA256.HashData(binary);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            var payload = reader.GetString(2);
            if (!((byte[])reader[0]).AsSpan().SequenceEqual(binary) ||
                !((byte[])reader[1]).AsSpan().SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(payload))))
                return null;
            var context = JsonSerializer.Deserialize<ContextualizedActivityInterval>(payload);
            if (context is null || context.Id != id || await reader.ReadAsync(cancellationToken)) return null;
            result.Add(context);
        }
        return result;
    }
}
