using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record PlanningScheduleRevision(Guid RevisionId, Guid SiteId, DateOnly EffectiveFrom,
    IReadOnlyList<PlanningShiftDefinition> Shifts, Guid CreatedByUserId, DateTime CreatedAtUtc)
{
    public long RevisionNumber { get; init; }
}

public sealed record PlanningRuntimeRevision(Guid RevisionId, Guid SiteId, DateOnly EffectiveFrom,
    long RevisionNumber, PlanningRuntimeSnapshotPayload? Snapshot);

// Storage only: callers must authorize site access and actor identity before invoking this store.
// Saved revisions are not runtime activation instructions.
public sealed class SqlServerPlanningScheduleStore(string connectionString)
{
    public async Task<PlanningScheduleRevision> CreateAsync(Guid siteId, DateOnly effectiveFrom,
        IReadOnlyList<PlanningShiftDefinition> shifts, Guid actorId, CancellationToken cancellationToken)
    {
        return await SaveAsync(siteId, effectiveFrom, shifts, actorId, null, null, cancellationToken);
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
            actorId, Convert.FromHexString(preview.SourceSha256), null, cancellationToken);
    }

    public Task<PlanningScheduleRevision> CreateWithRuntimeSnapshotAsync(Guid siteId, DateOnly effectiveFrom,
        IReadOnlyList<PlanningShiftDefinition> shifts, Guid actorId, PlanningRuntimeSnapshotPayload snapshot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.OrganizationSiteId != siteId)
            throw new ArgumentException("Runtime snapshot site must match the schedule site.");
        return SaveAsync(siteId, effectiveFrom, shifts, actorId, null, snapshot.Serialize(), cancellationToken);
    }

    public Task<PlanningScheduleRevision> ImportInitialRuntimeAsync(Guid siteId, DateOnly effectiveFrom,
        IReadOnlyList<PlanningShiftDefinition> shifts, Guid actorId, PlanningRuntimeSnapshotPayload snapshot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.OrganizationSiteId != siteId)
            throw new ArgumentException("Runtime snapshot site must match the schedule site.");
        PlanningScheduleValidation.Validate(shifts);
        var runtime = snapshot.Serialize();
        var canonical = JsonSerializer.Serialize(new { siteId, effectiveFrom, shifts, runtime });
        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical));
        return SaveAsync(siteId, effectiveFrom, shifts, actorId, digest, runtime, cancellationToken);
    }

    private async Task<PlanningScheduleRevision> SaveAsync(Guid siteId, DateOnly effectiveFrom,
        IReadOnlyList<PlanningShiftDefinition> shifts, Guid actorId, byte[]? bootstrapDigest, string? runtimePayload,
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
        if (runtimePayload is not null)
        {
            var snapshot = PlanningRuntimeSnapshotPayload.Deserialize(runtimePayload);
            await using var hierarchy = connection.CreateCommand();
            hierarchy.Transaction = transaction;
            hierarchy.CommandText = """
                SELECT COUNT_BIG(*) FROM dbo.OrganizationSite s
                JOIN dbo.OrganizationCompany c ON c.CompanyId = s.CompanyId
                WHERE s.SiteId = @site AND c.CompanyId = @company AND c.IsActive = 1;
                """;
            hierarchy.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
            hierarchy.Parameters.Add("@company", SqlDbType.UniqueIdentifier).Value = snapshot.OrganizationCompanyId;
            if ((long)(await hierarchy.ExecuteScalarAsync(cancellationToken) ?? 0L) != 1)
                throw new ArgumentException("Runtime snapshot company does not own the site.");
            foreach (var line in snapshot.Lines)
            {
                await using var scope = connection.CreateCommand();
                scope.Transaction = transaction;
                scope.CommandText = """
                    SELECT COUNT_BIG(*) FROM dbo.OrganizationProductionLine l
                    JOIN dbo.OrganizationDepartment d ON d.DepartmentId = l.DepartmentId
                    WHERE l.ProductionLineId = @line AND d.SiteId = @site
                      AND l.IsActive = 1 AND d.IsActive = 1;
                    """;
                scope.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
                scope.Parameters.Add("@line", SqlDbType.UniqueIdentifier).Value = line.OrganizationLineId;
                if ((long)(await scope.ExecuteScalarAsync(cancellationToken) ?? 0L) != 1)
                    throw new ArgumentException("Runtime snapshot line does not belong to the active site hierarchy.");
            }
        }
        if (bootstrapDigest is not null)
        {
            await using (var receipt = connection.CreateCommand())
            {
                receipt.Transaction = transaction;
                receipt.CommandText = """
                    SELECT RevisionId, EffectiveFrom, SchedulePayload, CreatedByUserId, CreatedAtUtc, RevisionNumber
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
                        reader.GetGuid(3), DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc))
                    { RevisionNumber = reader.GetInt64(5) };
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
                (RevisionId, SiteId, EffectiveFrom, SchedulePayload, CreatedByUserId, CreatedAtUtc, BootstrapSourceSha256, RevisionNumber, RuntimeSnapshotPayload)
            OUTPUT INSERTED.CreatedAtUtc, INSERTED.RevisionNumber
            SELECT @revision, @site, @effective, @payload, @actor, SYSUTCDATETIME(), @digest,
                COALESCE(MAX(RevisionNumber), CONVERT(bigint, 0)) + 1, @runtime
            FROM dbo.PlanningScheduleRevision WHERE SiteId = @site;
            """;
        command.Parameters.Add("@revision", SqlDbType.UniqueIdentifier).Value = revisionId;
        command.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
        command.Parameters.Add("@effective", SqlDbType.Date).Value = effectiveFrom.ToDateTime(TimeOnly.MinValue);
        command.Parameters.Add("@payload", SqlDbType.NVarChar, -1).Value = payload;
        command.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        command.Parameters.Add("@digest", SqlDbType.Binary, 32).Value = (object?)bootstrapDigest ?? DBNull.Value;
        command.Parameters.Add("@runtime", SqlDbType.NVarChar, -1).Value = (object?)runtimePayload ?? DBNull.Value;
        DateTime created;
        long revisionNumber;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Schedule revision was not saved.");
            created = reader.GetDateTime(0);
            revisionNumber = reader.GetInt64(1);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(revisionId, siteId, effectiveFrom, Deserialize(payload), actorId,
            DateTime.SpecifyKind(created, DateTimeKind.Utc)) { RevisionNumber = revisionNumber };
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
            SELECT RevisionId, SiteId, EffectiveFrom, SchedulePayload, CreatedByUserId, CreatedAtUtc, RevisionNumber
            FROM dbo.PlanningScheduleRevision
            WHERE SiteId = @site
            ORDER BY EffectiveFrom DESC, RevisionNumber DESC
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
                DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc)) { RevisionNumber = reader.GetInt64(6) });
        return result;
    }

    // Resolves the saved site snapshot only; runtime activation and historical roster protection
    // are separate responsibilities. A later effective date wins, then the site revision number.
    public async Task<PlanningScheduleRevision?> ResolveAsync(Guid siteId, DateOnly businessDate,
        CancellationToken cancellationToken)
    {
        if (siteId == Guid.Empty || businessDate == default)
            throw new ArgumentException("Site and business date are required.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (1) RevisionId, EffectiveFrom, SchedulePayload, CreatedByUserId, CreatedAtUtc, RevisionNumber
            FROM dbo.PlanningScheduleRevision
            WHERE SiteId = @site AND EffectiveFrom <= @date
            ORDER BY EffectiveFrom DESC, RevisionNumber DESC;
            """;
        command.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
        command.Parameters.Add("@date", SqlDbType.Date).Value = businessDate.ToDateTime(TimeOnly.MinValue);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;
        return new PlanningScheduleRevision(reader.GetGuid(0), siteId,
            DateOnly.FromDateTime(reader.GetDateTime(1)), Deserialize(reader.GetString(2)),
            reader.GetGuid(3), DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc))
            { RevisionNumber = reader.GetInt64(5) };
    }

    // Select the winning revision before inspecting its payload. A missing payload is
    // explicit and must not cause fallback to an older revision or legacy configuration.
    public async Task<PlanningRuntimeRevision?> ResolveRuntimeAsync(Guid siteId, DateOnly businessDate,
        CancellationToken cancellationToken)
    {
        if (siteId == Guid.Empty || businessDate == default)
            throw new ArgumentException("Site and business date are required.");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (1) RevisionId, EffectiveFrom, RevisionNumber, RuntimeSnapshotPayload
            FROM dbo.PlanningScheduleRevision
            WHERE SiteId = @site AND EffectiveFrom <= @date
            ORDER BY EffectiveFrom DESC, RevisionNumber DESC;
            """;
        command.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
        command.Parameters.Add("@date", SqlDbType.Date).Value = businessDate.ToDateTime(TimeOnly.MinValue);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;
        var snapshot = reader.IsDBNull(3) ? null : PlanningRuntimeSnapshotPayload.Deserialize(reader.GetString(3));
        if (snapshot is not null && snapshot.OrganizationSiteId != siteId)
            throw new InvalidOperationException("Stored runtime snapshot site does not match its revision.");
        return new(reader.GetGuid(0), siteId, DateOnly.FromDateTime(reader.GetDateTime(1)),
            reader.GetInt64(2), snapshot);
    }

    // Automatic startup is deliberately limited to a single commissioned revision.
    // Multiple saved revisions require an explicit date until activation is qualified.
    public async Task<PlanningRuntimeRevision> ResolveSingleRuntimeAsync(Guid siteId,
        CancellationToken cancellationToken)
    {
        if (siteId == Guid.Empty)
            throw new ArgumentException("Site is required.", nameof(siteId));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (2) RevisionId, EffectiveFrom, RevisionNumber, RuntimeSnapshotPayload
            FROM dbo.PlanningScheduleRevision WHERE SiteId = @site
            ORDER BY EffectiveFrom DESC, RevisionNumber DESC;
            """;
        command.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(3))
            throw new InvalidOperationException("A commissioned runtime planning snapshot is required.");
        var snapshot = PlanningRuntimeSnapshotPayload.Deserialize(reader.GetString(3));
        var revision = new PlanningRuntimeRevision(reader.GetGuid(0), siteId,
            DateOnly.FromDateTime(reader.GetDateTime(1)), reader.GetInt64(2), snapshot);
        if (snapshot.OrganizationSiteId != siteId || await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("Automatic planning requires one matching site revision; specify a business date for multiple revisions.");
        return revision;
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
