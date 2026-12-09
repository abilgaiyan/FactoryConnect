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
        return await SaveAsync(siteId, effectiveFrom, shifts, actorId, null, cancellationToken);
    }

    // Explicit bootstrap only. Never replaces an existing schedule, including a prior import.
    public async Task<PlanningScheduleRevision> ImportInitialAsync(Guid siteId, byte[] document,
        string confirmedDigest, Guid actorId, CancellationToken cancellationToken)
    {
        var preview = PlanningScheduleBootstrapPreview.Read(document);
        if (preview.Schedule.SiteId != siteId ||
            !string.Equals(preview.SourceSha256, confirmedDigest, StringComparison.Ordinal))
            throw new ArgumentException("Bootstrap site or confirmed digest does not match.");
        return await SaveAsync(siteId, preview.Schedule.EffectiveFrom, preview.Schedule.Shifts,
            actorId, Convert.FromHexString(preview.SourceSha256), cancellationToken);
    }

    private async Task<PlanningScheduleRevision> SaveAsync(Guid siteId, DateOnly effectiveFrom,
        IReadOnlyList<PlanningShiftDefinition> shifts, Guid actorId, byte[]? bootstrapDigest,
        CancellationToken cancellationToken)
    {
        if (siteId == Guid.Empty || actorId == Guid.Empty || effectiveFrom == default)
            throw new ArgumentException("Site, actor and effective date are required.");
        PlanningScheduleValidation.Validate(shifts);
        var payload = JsonSerializer.Serialize(shifts);
        var revisionId = Guid.NewGuid();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await LockSiteAsync(connection, transaction, siteId, cancellationToken);
        if (bootstrapDigest is not null)
        {
            await using (var receipt = connection.CreateCommand())
            {
                receipt.Transaction = transaction;
                receipt.CommandText = """
                    SELECT RevisionId, EffectiveFrom, SchedulePayload, CreatedByUserId, CreatedAtUtc
                    FROM dbo.PlanningScheduleRevision
                    WHERE SiteId = @site AND BootstrapSourceSha256 = @digest;
                    """;
                receipt.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
                receipt.Parameters.Add("@digest", SqlDbType.Binary, 32).Value = bootstrapDigest;
                await using var reader = await receipt.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    var prior = new PlanningScheduleRevision(reader.GetGuid(0), siteId,
                        DateOnly.FromDateTime(reader.GetDateTime(1)), Deserialize(reader.GetString(2)),
                        reader.GetGuid(3), DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc));
                    await reader.DisposeAsync();
                    await transaction.CommitAsync(cancellationToken);
                    return prior;
                }
            }
            await using var existing = connection.CreateCommand();
            existing.Transaction = transaction;
            existing.CommandText = """
                SELECT COUNT_BIG(*) FROM dbo.PlanningScheduleRevision WHERE SiteId = @site;
                """;
            existing.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
            if ((long)(await existing.ExecuteScalarAsync(cancellationToken) ?? 0L) != 0)
                throw new InvalidOperationException("Initial import requires a site without saved schedule revisions.");
        }
        foreach (var shift in Deserialize(payload))
        {
            await using var scope = connection.CreateCommand();
            scope.Transaction = transaction;
            scope.CommandText = """
                SELECT COUNT_BIG(*) FROM dbo.OrganizationSite s
                WHERE s.SiteId = @site AND s.IsActive = 1
                  AND (@line IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.OrganizationProductionLine l
                    JOIN dbo.OrganizationDepartment d ON d.DepartmentId = l.DepartmentId
                    WHERE l.ProductionLineId = @line AND d.SiteId = s.SiteId
                      AND l.IsActive = 1 AND d.IsActive = 1))
                  AND (@machine IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.OrganizationMachine m
                    JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId = m.ProductionLineId
                    JOIN dbo.OrganizationDepartment d ON d.DepartmentId = l.DepartmentId
                    WHERE m.MachineId = @machine AND d.SiteId = s.SiteId
                      AND (@line IS NULL OR l.ProductionLineId = @line)
                      AND m.IsActive = 1 AND l.IsActive = 1 AND d.IsActive = 1));
                """;
            scope.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
            scope.Parameters.Add("@line", SqlDbType.UniqueIdentifier).Value = (object?)shift.ProductionLineId ?? DBNull.Value;
            scope.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = (object?)shift.MachineId ?? DBNull.Value;
            if ((long)(await scope.ExecuteScalarAsync(cancellationToken) ?? 0L) != 1)
                throw new ArgumentException("Schedule scope does not belong to an active site hierarchy.", nameof(shifts));
        }
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT dbo.PlanningScheduleRevision
                (RevisionId, SiteId, EffectiveFrom, SchedulePayload, CreatedByUserId, CreatedAtUtc, BootstrapSourceSha256)
            OUTPUT INSERTED.CreatedAtUtc
            VALUES (@revision, @site, @effective, @payload, @actor, SYSUTCDATETIME(), @digest);
            """;
        command.Parameters.Add("@revision", SqlDbType.UniqueIdentifier).Value = revisionId;
        command.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
        command.Parameters.Add("@effective", SqlDbType.Date).Value = effectiveFrom.ToDateTime(TimeOnly.MinValue);
        command.Parameters.Add("@payload", SqlDbType.NVarChar, -1).Value = payload;
        command.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        command.Parameters.Add("@digest", SqlDbType.Binary, 32).Value = (object?)bootstrapDigest ?? DBNull.Value;
        var created = (DateTime)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("Schedule revision was not saved."));
        await transaction.CommitAsync(cancellationToken);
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

    // All schedule writers must acquire the same site lock before checking or inserting revisions.
    // Transaction ownership releases the lock on commit or rollback.
    private static async Task LockSiteAsync(SqlConnection connection, SqlTransaction transaction,
        Guid siteId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT_BIG(*) FROM dbo.OrganizationSite WITH (UPDLOCK, HOLDLOCK)
            WHERE SiteId = @site AND IsActive = 1;
            """;
        command.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
        if ((long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L) != 1)
            throw new ArgumentException("An active site is required.", nameof(siteId));
    }

    private static PlanningShiftDefinition[] Deserialize(string payload)
    {
        var shifts = JsonSerializer.Deserialize<PlanningShiftDefinition[]>(payload)
            ?? throw new InvalidOperationException("Schedule payload is missing.");
        PlanningScheduleValidation.Validate(shifts);
        return shifts;
    }
}
