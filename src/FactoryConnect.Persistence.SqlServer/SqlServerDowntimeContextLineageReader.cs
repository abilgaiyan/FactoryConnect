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
        cancellationToken.ThrowIfCancellationRequested();

        const int batchSize = 128;
        const int maximumContexts = 100000;

        var groups = facts
            .GroupBy(x => x.Fact.SourceContextualizedActivityIntervalId)
            .ToArray();

        if (groups.Any(x => x.Key is null) ||
            groups.Length > maximumContexts)
            return null;

        if (groups.Length == 0)
            return [];

        var result = new List<ContextualizedActivityInterval>(groups.Length);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        try
        {
            foreach (var batch in groups.Chunk(batchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var expected = new Dictionary<string, byte[]>(
                    StringComparer.Ordinal);

                await using var command = connection.CreateCommand();
                var parameters = new List<string>(batch.Length);

                for (var i = 0; i < batch.Length; i++)
                {
                    var identity = batch[i].Key!.Value.Value;
                    var binary = OrdinalStringKeyCodec.Encode(identity);
                    var hash = SHA256.HashData(binary);
                    var hashKey = Convert.ToHexString(hash);

                    if (!expected.TryAdd(hashKey,binary))
                        return null;

                    var name = $"@Hash{i}";
                    parameters.Add(name);
                    command.Parameters.Add(name,SqlDbType.Binary,32).Value = hash;
                }

                command.CommandText = $"""
                    SELECT IdentityHash, IdentityBinary, PayloadHash, Payload
                    FROM dbo.ContextualizedActivityOutput
                    WHERE IdentityHash IN ({string.Join(",",parameters)});
                    """;

                var found = new Dictionary<
                    ContextualizedActivityIntervalId,
                    ContextualizedActivityInterval>();

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    var hashKey = Convert.ToHexString((byte[])reader[0]);
                    var binary = (byte[])reader[1];
                    var payload = reader.GetString(3);

                    if (!expected.Remove(hashKey,out var expectedBinary) ||
                        !binary.AsSpan().SequenceEqual(expectedBinary) ||
                        !((byte[])reader[2]).AsSpan().SequenceEqual(
                            SHA256.HashData(Encoding.UTF8.GetBytes(payload))))
                        return null;

                    ContextualizedActivityInterval? context;

                    try
                    {
                        context = JsonSerializer.Deserialize<
                            ContextualizedActivityInterval>(payload);
                    }
                    catch (JsonException)
                    {
                        return null;
                    }

                    if (context is null ||
                        !OrdinalStringKeyCodec.Encode(context.Id.Value)
                            .AsSpan().SequenceEqual(expectedBinary) ||
                        !found.TryAdd(context.Id,context))
                        return null;
                }

                if (expected.Count != 0 || found.Count != batch.Length)
                    return null;

                foreach (var group in batch)
                {
                    if (!found.TryGetValue(group.Key!.Value,out var context) ||
                        group.Any(x =>
                            x.Fact.MachineId != context.MachineId ||
                            x.Fact.CompanyId != context.CompanyId ||
                            x.Fact.SiteId != context.SiteId ||
                            x.Fact.ProductionLineId != context.ProductionLineId ||
                            x.Fact.ShiftId != context.ShiftId ||
                            x.Fact.ShiftScheduleAssignmentId != context.ShiftScheduleAssignmentId ||
                            x.Fact.StartsAtUtc < context.StartsAtUtc ||
                            x.Fact.EndsAtUtc > context.EndsAtUtc))
                        return null;

                    result.Add(context);
                }
            }

            return result;
        }
        catch (SqlException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }
}
