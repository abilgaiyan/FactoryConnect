using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record PlanningScheduleRevision(Guid RevisionId, Guid SiteId, DateOnly EffectiveFrom,
    IReadOnlyList<PlanningShiftDefinition> Shifts, Guid CreatedByUserId, DateTime CreatedAtUtc);

// Storage only: callers must authorize site access and actor identity before invoking this store.
// Saved revisions are not runtime activation instructions.
public sealed class SqlServerPlanningScheduleStore(string connectionString)
{
    public async Task<PlanningScheduleRevision> CreateAsync(Guid siteId, DateOnly effectiveFrom,
        IReadOnlyList<PlanningShiftDefinition> shifts, Guid actorId, CancellationToken cancellationToken)
    {
        if (siteId == Guid.Empty || actorId == Guid.Empty || effectiveFrom == default)
            throw new ArgumentException("Site, actor and effective date are required.");
        PlanningScheduleValidation.Validate(shifts);
        var payload = JsonSerializer.Serialize(shifts);
        var revisionId = Guid.NewGuid();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT dbo.PlanningScheduleRevision
                (RevisionId, SiteId, EffectiveFrom, SchedulePayload, CreatedByUserId, CreatedAtUtc)
            OUTPUT INSERTED.CreatedAtUtc
            VALUES (@revision, @site, @effective, @payload, @actor, SYSUTCDATETIME());
            """;
        command.Parameters.Add("@revision", SqlDbType.UniqueIdentifier).Value = revisionId;
        command.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
        command.Parameters.Add("@effective", SqlDbType.Date).Value = effectiveFrom.ToDateTime(TimeOnly.MinValue);
        command.Parameters.Add("@payload", SqlDbType.NVarChar, -1).Value = payload;
        command.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        var created = (DateTime)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("Schedule revision was not saved."));
        return new(revisionId, siteId, effectiveFrom, Deserialize(payload), actorId,
            DateTime.SpecifyKind(created, DateTimeKind.Utc));
    }

    public async Task<IReadOnlyList<PlanningScheduleRevision>> ListAsync(Guid siteId, int offset,
        int pageSize, CancellationToken cancellationToken)
    {
        if (siteId == Guid.Empty || offset < 0 || pageSize is < 1 or > 100)
            throw new ArgumentException("Valid site and paging parameters are required.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT RevisionId, SiteId, EffectiveFrom, SchedulePayload, CreatedByUserId, CreatedAtUtc
            FROM dbo.PlanningScheduleRevision
            WHERE SiteId = @site
            ORDER BY EffectiveFrom DESC, RevisionId DESC
            OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;
            """;
        command.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
        command.Parameters.Add("@offset", SqlDbType.Int).Value = offset;
        command.Parameters.Add("@size", SqlDbType.Int).Value = pageSize;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<PlanningScheduleRevision>();
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new(reader.GetGuid(0), reader.GetGuid(1), DateOnly.FromDateTime(reader.GetDateTime(2)),
                Deserialize(reader.GetString(3)), reader.GetGuid(4),
                DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc)));
        return result;
    }

    private static IReadOnlyList<PlanningShiftDefinition> Deserialize(string payload)
    {
        var shifts = JsonSerializer.Deserialize<PlanningShiftDefinition[]>(payload)
            ?? throw new InvalidOperationException("Schedule payload is missing.");
        PlanningScheduleValidation.Validate(shifts);
        return shifts;
    }
}
