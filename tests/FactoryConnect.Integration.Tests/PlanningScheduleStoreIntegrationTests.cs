using System.Data;
using System.Text;
using FactoryConnect.Edge;
using Microsoft.Extensions.Configuration;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class PlanningScheduleStoreIntegrationTests
{
    [Fact]
    public async Task RevisionsRoundTripWithoutReplacingHistoryOrLeakingOtherSites()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using (var transaction = connection.BeginTransaction())
        {
            foreach (var migration in SqlMigrationCatalog.Load().Migrations)
                await SqlServerMigrationExecutor.ExecuteAsync(connection, transaction, migration, CancellationToken.None);
            await transaction.CommitAsync();
        }

        var company = Guid.NewGuid();
        var site = Guid.NewGuid();
        var otherSite = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var importSite = Guid.NewGuid();
        await using (var seed = connection.CreateCommand())
        {
            seed.CommandText = """
                INSERT dbo.OrganizationCompany (CompanyId, Code, DisplayName, IsActive)
                VALUES (@company, N'TEST', N'Test company', 1);
                INSERT dbo.OrganizationSite (SiteId, CompanyId, Code, DisplayName, IsActive)
                VALUES (@site, @company, N'A', N'Site A', 1),
                       (@other, @company, N'B', N'Site B', 1),
                       (@import, @company, N'C', N'Import site', 1);
                INSERT dbo.LocalUser (UserId, Username, PasswordSalt, PasswordHash, Iterations, RoleName, IsActive)
                VALUES (@actor, N'planning-test', CONVERT(binary(32), 0x01),
                        CONVERT(binary(32), 0x02), 100000, N'Administrator', 1);
                """;
            seed.Parameters.Add("@company", SqlDbType.UniqueIdentifier).Value = company;
            seed.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = site;
            seed.Parameters.Add("@other", SqlDbType.UniqueIdentifier).Value = otherSite;
            seed.Parameters.Add("@import", SqlDbType.UniqueIdentifier).Value = importSite;
            seed.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
            await seed.ExecuteNonQueryAsync();
        }

        var store = new SqlServerPlanningScheduleStore(database.ConnectionString);
        var date = new DateOnly(2027, 1, 1);
        var original = await store.CreateAsync(site, date,
            [new("Night", new(22, 0), new(6, 0), [new(new(23, 45), new(0, 15))])],
            actor, CancellationToken.None);
        var successor = await store.CreateAsync(site, date.AddDays(1),
            [new("Day", new(6, 0), new(14, 0), [])], actor, CancellationToken.None);
        var foreign = await store.CreateAsync(otherSite, date,
            [new("Other", new(8, 0), new(16, 0), [])], actor, CancellationToken.None);

        var reopened = new SqlServerPlanningScheduleStore(database.ConnectionString);
        var first = Assert.Single(await reopened.ListAsync(site, 0, 1, CancellationToken.None));
        var second = Assert.Single(await reopened.ListAsync(site, 1, 1, CancellationToken.None));
        Assert.Equal(successor.RevisionId, first.RevisionId);
        Assert.Equal(original.RevisionId, second.RevisionId);
        Assert.Equal(site, second.SiteId);
        Assert.Equal(actor, second.CreatedByUserId);
        Assert.Equal(date, second.EffectiveFrom);
        Assert.Equal(original.CreatedAtUtc, second.CreatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, second.CreatedAtUtc.Kind);
        var shift = Assert.Single(second.Shifts);
        Assert.Equal("Night", shift.Name);
        Assert.Equal(new TimeOnly(22, 0), shift.Start);
        Assert.Equal(new TimeOnly(6, 0), shift.End);
        Assert.Equal(new PlanningBreakWindow(new(23, 45), new(0, 15)), Assert.Single(shift.Breaks));
        Assert.Empty(await reopened.ListAsync(site, 2, 1, CancellationToken.None));
        Assert.Equal(foreign.RevisionId,
            Assert.Single(await reopened.ListAsync(otherSite, 0, 100, CancellationToken.None)).RevisionId);

        await Assert.ThrowsAsync<ArgumentException>(() => reopened.CreateAsync(site, date,
            [new("Invalid", new(6, 0), new(6, 0), [])], actor, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => reopened.CreateAsync(Guid.NewGuid(), date,
            [new("Day", new(6, 0), new(14, 0), [])], actor, CancellationToken.None));
        await Assert.ThrowsAsync<SqlException>(() => reopened.CreateAsync(site, date,
            [new("Day", new(6, 0), new(14, 0), [])], Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => reopened.CreateAsync(site, date,
            [new PlanningShiftDefinition("Day", new(6, 0), new(14, 0), []) { MachineId = Guid.NewGuid() }],
            actor, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => reopened.CreateAsync(site, date,
            [new PlanningShiftDefinition("Day", new(6, 0), new(14, 0), []) { ProductionLineId = Guid.NewGuid() }],
            actor, CancellationToken.None));
        Assert.Equal(2, (await reopened.ListAsync(site, 0, 100, CancellationToken.None)).Count);

        Assert.Equal(1L, original.RevisionNumber);
        Assert.Equal(2L, successor.RevisionNumber);
        Assert.Equal(1L, foreign.RevisionNumber);
        Assert.Null(await reopened.ResolveAsync(site, date.AddDays(-1), CancellationToken.None));
        Assert.Null(await reopened.ResolveAsync(Guid.NewGuid(), date, CancellationToken.None));
        Assert.Equal(original.RevisionId, (await reopened.ResolveAsync(site, date, CancellationToken.None))!.RevisionId);
        Assert.Equal(successor.RevisionId, (await reopened.ResolveAsync(site, date.AddDays(1), CancellationToken.None))!.RevisionId);

        var concurrent = await Task.WhenAll(
            store.CreateAsync(site, date.AddDays(1), [new("Day A", new(7, 0), new(15, 0), [])], actor, CancellationToken.None),
            reopened.CreateAsync(site, date.AddDays(1), [new("Day B", new(8, 0), new(16, 0), [])], actor, CancellationToken.None));
        Assert.Equal(new long[] { 3, 4 }, concurrent.Select(x => x.RevisionNumber).OrderBy(x => x).ToArray());
        var winner = concurrent.Single(x => x.RevisionNumber == 4);
        var future = await store.CreateAsync(site, date.AddDays(10),
            [new("Future", new(9, 0), new(17, 0), [])], actor, CancellationToken.None);
        Assert.Equal(5L, future.RevisionNumber);
        Assert.Equal(winner.RevisionId, (await reopened.ResolveAsync(site, date.AddDays(9), CancellationToken.None))!.RevisionId);
        Assert.Equal(future.RevisionId, (await reopened.ResolveAsync(site, date.AddDays(10), CancellationToken.None))!.RevisionId);
        Assert.Equal(original.RevisionId, (await reopened.ResolveAsync(site, date, CancellationToken.None))!.RevisionId);
        Assert.Equal(foreign.RevisionId, (await reopened.ResolveAsync(otherSite, date.AddDays(10), CancellationToken.None))!.RevisionId);
        var ordered = await reopened.ListAsync(site, 0, 100, CancellationToken.None);
        Assert.Equal(new long[] { 5, 4, 3, 2, 1 }, ordered.Select(x => x.RevisionNumber).ToArray());

        var department = Guid.NewGuid();
        var line = Guid.NewGuid();
        await using (var seed = connection.CreateCommand())
        {
            seed.CommandText = """
                INSERT dbo.OrganizationDepartment (DepartmentId, SiteId, Code, DisplayName, IsActive)
                VALUES (@department, @site, N'D', N'Department', 1);
                INSERT dbo.OrganizationProductionLine (ProductionLineId, DepartmentId, Code, DisplayName, IsActive)
                VALUES (@line, @department, N'L', N'Line', 1);
                """;
            seed.Parameters.Add("@department", SqlDbType.UniqueIdentifier).Value = department;
            seed.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = site;
            seed.Parameters.Add("@line", SqlDbType.UniqueIdentifier).Value = line;
            await seed.ExecuteNonQueryAsync();
        }
        var runtimeDate = date.AddDays(20);
        var runtime = new PlanningRuntimeSnapshotPayload(1, site, company, "site-a", "company-a",
            [new(line, "line-a")], new PlanningRuntimeSnapshot(
                [new("shift-assignment", "company-a", "site-a", "line-a", "UTC", "night", "Night",
                    new(22, 0), new(6, 0), 0, [DayOfWeek.Monday], runtimeDate, null)],
                [new("planned-assignment", "company-a", "site-a", "line-a", "UTC",
                    [DayOfWeek.Monday], runtimeDate, null,
                    [new(new(22, 0), new(6, 0), 0)], [new(new(23, 0), new(23, 15), 0)])]));
        PlanningShiftDefinition[] runtimeShifts = [new("Night", new(22, 0), new(6, 0),
            [new(new(23, 0), new(23, 15))]) { ProductionLineId = line }];
        Assert.Null(await reopened.ResolveRuntimeAsync(site, date.AddDays(-1), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateWithRuntimeSnapshotAsync(site,
            runtimeDate, runtimeShifts, actor, runtime with { OrganizationCompanyId = Guid.NewGuid() }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateWithRuntimeSnapshotAsync(site,
            runtimeDate, runtimeShifts, actor, runtime with { Lines = [new(Guid.NewGuid(), "line-a")] }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateWithRuntimeSnapshotAsync(otherSite,
            runtimeDate, runtimeShifts, actor, runtime, CancellationToken.None));
        await Assert.ThrowsAsync<SqlException>(() => store.CreateWithRuntimeSnapshotAsync(site,
            runtimeDate, runtimeShifts, Guid.NewGuid(), runtime, CancellationToken.None));
        Assert.Equal(5, (await reopened.ListAsync(site, 0, 100, CancellationToken.None)).Count);
        var runtimeRevision = await store.CreateWithRuntimeSnapshotAsync(site, runtimeDate,
            runtimeShifts, actor, runtime, CancellationToken.None);
        Assert.Equal(6L, runtimeRevision.RevisionNumber);
        var resolved = await reopened.ResolveRuntimeAsync(site, runtimeDate, CancellationToken.None);
        Assert.NotNull(resolved);
        Assert.Equal(runtimeRevision.RevisionId, resolved.RevisionId);
        Assert.NotNull(resolved.Snapshot);
        Assert.Equal(runtime.Serialize(), resolved.Snapshot.Serialize());
        Assert.Null((await reopened.ResolveRuntimeAsync(site, runtimeDate.AddDays(-1), CancellationToken.None))!.Snapshot);
        var startupSettings = new Dictionary<string, string?>
        {
            ["Edge:SqlPlanningEnabled"] = "true",
            ["Edge:SqlPlanningBusinessDate"] = runtimeDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["PersistenceProviders:SqlServer:ConnectionString"] = database.ConnectionString,
            ["ProductionProcessing:OrganizationSiteId"] = site.ToString()
        };
        var startupConfiguration = new ConfigurationBuilder().AddInMemoryCollection(startupSettings).Build();
        var loaded = await EdgePlanningSnapshotLoader.LoadAsync(startupConfiguration, CancellationToken.None);
        Assert.NotNull(loaded);
        Assert.Equal(runtime.Serialize(), Assert.Single(loaded).Serialize());

        var withoutSnapshot = await store.CreateAsync(site, runtimeDate.AddDays(1), runtimeShifts,
            actor, CancellationToken.None);
        var missing = await reopened.ResolveRuntimeAsync(site, runtimeDate.AddDays(1), CancellationToken.None);
        Assert.NotNull(missing);
        Assert.Equal(withoutSnapshot.RevisionId, missing.RevisionId);
        Assert.Null(missing.Snapshot);
        Assert.Equal(runtimeRevision.RevisionId,
            (await reopened.ResolveRuntimeAsync(site, runtimeDate, CancellationToken.None))!.RevisionId);

        startupSettings["Edge:SqlPlanningBusinessDate"] = runtimeDate.AddDays(1)
            .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var missingConfiguration = new ConfigurationBuilder().AddInMemoryCollection(startupSettings).Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EdgePlanningSnapshotLoader.LoadAsync(missingConfiguration, CancellationToken.None));

        var document = BootstrapDocument(importSite);
        var digest = PlanningScheduleBootstrapPreview.Read(document).SourceSha256;
        await Assert.ThrowsAsync<ArgumentException>(() => reopened.ImportInitialAsync(site,
            document, digest, actor, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => reopened.ImportInitialAsync(importSite,
            document, "wrong", actor, CancellationToken.None));
        await Assert.ThrowsAsync<SqlException>(() => reopened.ImportInitialAsync(importSite,
            document, digest, Guid.NewGuid(), CancellationToken.None));
        Assert.Empty(await reopened.ListAsync(importSite, 0, 100, CancellationToken.None));

        var results = await Task.WhenAll(
            store.ImportInitialAsync(importSite, document, digest, actor, CancellationToken.None),
            reopened.ImportInitialAsync(importSite, document, digest, actor, CancellationToken.None));
        Assert.Equal(results[0].RevisionId, results[1].RevisionId);
        Assert.Equal(results[0].CreatedAtUtc, results[1].CreatedAtUtc);
        Assert.Equal(1L, results[0].RevisionNumber);
        Assert.Equal(results[0].RevisionNumber, results[1].RevisionNumber);
        Assert.Equal(results[0].RevisionId,
            Assert.Single(await reopened.ListAsync(importSite, 0, 100, CancellationToken.None)).RevisionId);

        var edited = await store.CreateAsync(importSite, date.AddDays(1),
            [new("Edited", new(6, 0), new(14, 0), [])], actor, CancellationToken.None);
        var retry = await reopened.ImportInitialAsync(importSite, document, digest, actor, CancellationToken.None);
        Assert.Equal(results[0].RevisionId, retry.RevisionId);
        Assert.Equal(1L, retry.RevisionNumber);
        Assert.Equal(2L, edited.RevisionNumber);
        var changed = BootstrapDocument(importSite, "Changed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.ImportInitialAsync(importSite,
            changed, PlanningScheduleBootstrapPreview.Read(changed).SourceSha256, actor, CancellationToken.None));
        var existingSiteDocument = BootstrapDocument(site);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.ImportInitialAsync(site,
            existingSiteDocument, PlanningScheduleBootstrapPreview.Read(existingSiteDocument).SourceSha256,
            actor, CancellationToken.None));
        var saved = await reopened.ListAsync(importSite, 0, 100, CancellationToken.None);
        Assert.Equal(2, saved.Count);
        Assert.Equal(edited.RevisionId, saved[0].RevisionId);
    }

    private static byte[] BootstrapDocument(Guid site, string name = "Night") =>
        Encoding.UTF8.GetBytes($$"""
            {
              "siteId": "{{site}}", "effectiveFrom": "2027-01-01",
              "shifts": [{
                "name": "{{name}}", "start": "22:00:00", "end": "06:00:00",
                "shiftId": "22222222-2222-2222-2222-222222222222",
                "assignmentId": "33333333-3333-3333-3333-333333333333",
                "timeZoneId": "UTC", "effectiveFrom": "2027-01-01",
                "breaks": [{"start": "01:00:00", "end": "01:30:00", "startDayOffset": 1}]
              }]
            }
            """);
}
