using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class CatalogSearchSqlTests
{
    [Fact]
    public async Task PartAndOperationFiltersApplyBeforePagingAndPreserveScope()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        var ct = CancellationToken.None;
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(connection, TimeSpan.FromMinutes(2), ct);
        var parts = new SqlServerPartMasterStore(database.ConnectionString);
        var operations = new SqlServerOperationMasterStore(database.ConnectionString);
        var now = DateTimeOffset.UtcNow;
        await parts.UpsertAsync(new("A-001", "Other", null, 100m, true), "test", now, ct);
        await parts.UpsertAsync(new("B-001", "Gear blank", null, 200m, true), "test", now, ct);
        await parts.UpsertAsync(new("C-001", "Gear finish", null, 300m, false), "test", now, ct);
        await parts.UpsertAsync(new("D-%", "Literal percent", null, 400m, true), "test", now, ct);
        Assert.Equal("B-001", Assert.Single(await parts.ListAsync(false, 0, 1, "GEAR", null, ct)).PartNumber);
        Assert.Equal("C-001", Assert.Single(await parts.ListAsync(false, 1, 1, "gear", null, ct)).PartNumber);
        Assert.Empty(await parts.ListAsync(false, 2, 1, "gear", null, ct));
        Assert.Equal("C-001", Assert.Single(await parts.ListAsync(false, 0, 25, "gear", false, ct)).PartNumber);
        Assert.Equal("B-001", Assert.Single(await parts.ListAsync(false, 0, 25, "gear", true, ct)).PartNumber);
        Assert.Equal("D-%", Assert.Single(await parts.ListAsync(false, 0, 25, "%", null, ct)).PartNumber);
        Assert.Empty(await parts.ListAsync(true, 0, 25, "gear", false, ct));
        Assert.Equal(3, (await parts.ListAsync(true, 0, 25, ct)).Count);

        await operations.UpsertAsync(new("B-001", "A", "Other", null, true), "test", now, ct);
        await operations.UpsertAsync(new("B-001", "B", "Turning rough", null, true), "test", now, ct);
        await operations.UpsertAsync(new("B-001", "C", "Turning finish", 150m, false), "test", now, ct);
        await operations.UpsertAsync(new("C-001", "B", "Turning foreign", null, true), "test", now, ct);
        var first = Assert.Single(await operations.ListAsync("B-001", false, 0, 1, "TURNING", null, ct));
        Assert.Equal("B", first.OperationCode);
        Assert.Null(first.IdealCycleSeconds);
        var second = Assert.Single(await operations.ListAsync("B-001", false, 1, 1, "turning", null, ct));
        Assert.Equal("C", second.OperationCode);
        Assert.Equal(150m, second.IdealCycleSeconds);
        Assert.Empty(await operations.ListAsync("B-001", false, 2, 1, "turning", null, ct));
        Assert.Equal("C", Assert.Single(await operations.ListAsync("B-001", false, 0, 25, "turning", false, ct)).OperationCode);
        Assert.Equal("B", Assert.Single(await operations.ListAsync("B-001", false, 0, 25, "turning", true, ct)).OperationCode);
        Assert.Empty(await operations.ListAsync("C-001", true, 0, 25, ct));
        Assert.Equal(2, (await operations.ListAsync("B-001", true, 0, 25, ct)).Count);
    }
}
