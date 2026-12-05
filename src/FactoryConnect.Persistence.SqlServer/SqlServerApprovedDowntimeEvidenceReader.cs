using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record ApprovedDowntimeEvidence(Guid ExplanationId, Guid DecisionId, Guid MachineId,
    string StateProcessorId, long ObservationPosition, DateTimeOffset StartsAtUtc,
    DateTimeOffset EndsAtUtc, string ReasonCode);

/// <summary>Reads approved explanations in one statement; activity identity must still be verified.</summary>
public sealed class SqlServerApprovedDowntimeEvidenceReader(string connectionString)
{
    public async Task<IReadOnlyList<ApprovedDowntimeEvidence>> ReadAsync(
        Guid machineId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        if (machineId == Guid.Empty || fromUtc.Offset != TimeSpan.Zero ||
            toUtc.Offset != TimeSpan.Zero || fromUtc >= toUtc ||
            toUtc - fromUtc > TimeSpan.FromDays(31))
            throw new ArgumentException("Invalid machine or UTC interval.");
        const int limit = 10000;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (10001) e.ExplanationId, r.DecisionId, e.MachineId,
                e.StateProcessorId, e.ObservationPosition, e.ActivityStartsAtUtc,
                e.ActivityEndsAtUtc, e.ReasonCode
            FROM dbo.SupervisorDowntimeExplanation AS e
            INNER JOIN dbo.SupervisorDowntimeExplanationReview AS r ON r.ExplanationId = e.ExplanationId
            WHERE e.MachineId = @Machine AND e.ActivityStartsAtUtc < @To
                AND e.ActivityEndsAtUtc > @From AND r.Decision = N'Approved'
            ORDER BY e.ActivityStartsAtUtc, e.ExplanationId;
            """;
        command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = machineId;
        command.Parameters.Add("@From", SqlDbType.DateTimeOffset).Value = fromUtc;
        command.Parameters.Add("@To", SqlDbType.DateTimeOffset).Value = toUtc;
        var result = new List<ApprovedDowntimeEvidence>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (result.Count == limit)
                throw new InvalidDataException("Approved downtime evidence exceeds the reporting limit.");
            result.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.GetString(3), reader.GetInt64(4), reader.GetFieldValue<DateTimeOffset>(5),
                reader.GetFieldValue<DateTimeOffset>(6), reader.GetString(7)));
        }
        return result;
    }
}
