using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

internal sealed class SqlServerDowntimeContextLineageReader(string connectionString)
{
    internal async Task<IReadOnlyList<ContextualizedActivityInterval>?> ReadAsync(
        IReadOnlyList<PositionedMetricInputFact> facts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(facts);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        var result = new List<ContextualizedActivityInterval>();
        foreach (var group in facts.GroupBy(x => x.Fact.SourceContextualizedActivityIntervalId))
        {
            if (group.Key is null) return null;
            var identity = group.Key.Value.Value;
            var binary = OrdinalStringKeyCodec.Encode(identity);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT IdentityBinary, PayloadHash, Payload
                FROM dbo.ContextualizedActivityOutput WHERE IdentityHash = @Hash;
                """;
            command.Parameters.Add("@Hash", SqlDbType.Binary, 32).Value = SHA256.HashData(binary);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            var payload = reader.GetString(2);
            if (!((byte[])reader[0]).AsSpan().SequenceEqual(binary) ||
                !((byte[])reader[1]).AsSpan().SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(payload))))
                return null;
            ContextualizedActivityInterval? context;
            try { context = JsonSerializer.Deserialize<ContextualizedActivityInterval>(payload); }
            catch (JsonException) { return null; }
            if (context is null || context.Id != group.Key ||
                group.Any(x => x.Fact.MachineId != context.MachineId ||
                    x.Fact.CompanyId != context.CompanyId || x.Fact.SiteId != context.SiteId ||
                    x.Fact.ProductionLineId != context.ProductionLineId ||
                    x.Fact.ShiftId != context.ShiftId ||
                    x.Fact.ShiftScheduleAssignmentId != context.ShiftScheduleAssignmentId ||
                    x.Fact.StartsAtUtc < context.StartsAtUtc || x.Fact.EndsAtUtc > context.EndsAtUtc))
                return null;
            result.Add(context);
        }
        return result;
    }
}
