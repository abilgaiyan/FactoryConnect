using FactoryConnect.Api;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class LocalUserLifecycleTests
{
    [Fact]
    public async Task AccessChangesAndPasswordResetPermanentlyInvalidateOldSessions()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var users = new LocalUsers(database.ConnectionString);
        var ct = CancellationToken.None;
        const string original = "Original-test-password-1";
        const string replacement = "Replacement-test-password-2";
        await users.CreateAdminAsync("admin", original, ct);
        var admin = (await users.VerifyAsync("admin", original, ct))!.Value;
        await Assert.ThrowsAsync<InvalidOperationException>(() => users.CreateAdminAsync("other-admin", original, ct));
        var id = await users.CreateAsync(admin.Id, "supervisor", original, "Supervisor", ct);
        var first = (await users.VerifyAsync("supervisor", original, ct))!.Value;
        Assert.Equal(id, first.Id);
        Assert.True(await users.IsActiveAsync(id, "Supervisor", first.SessionVersion, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => users.ChangeAccessAsync(admin.Id, admin.Id, "Manager", false, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => users.ChangeAccessAsync(id, admin.Id, "Manager", false, ct));
        Assert.True(await users.ChangeAccessAsync(admin.Id, id, "Manager", false, ct));
        Assert.Null(await users.VerifyAsync("supervisor", original, ct));
        Assert.True(await users.ChangeAccessAsync(admin.Id, id, "Supervisor", true, ct));
        Assert.False(await users.IsActiveAsync(id, "Supervisor", first.SessionVersion, ct));
        var second = (await users.VerifyAsync("supervisor", original, ct))!.Value;
        Assert.NotEqual(first.SessionVersion, second.SessionVersion);
        Assert.True(await users.ResetPasswordAsync(admin.Id, id, replacement, ct));
        Assert.False(await users.IsActiveAsync(id, "Supervisor", second.SessionVersion, ct));
        Assert.Null(await users.VerifyAsync("supervisor", original, ct));
        var third = (await users.VerifyAsync("supervisor", replacement, ct))!.Value;
        Assert.Equal(id, third.Id);
        Assert.True(await users.IsActiveAsync(id, "Supervisor", third.SessionVersion, ct));
        Assert.Equal(2, (await users.ListAsync(ct)).Count);
        await using var audit = new SqlCommand("""
            SELECT ActionCode, PreviousRole, NewRole, PreviousIsActive, NewIsActive
            FROM dbo.AdministrationUserAudit
            WHERE ActorUserId = @actor AND TargetUserId = @target
            ORDER BY AuditId
            """, connection);
        audit.Parameters.AddWithValue("@actor", admin.Id);
        audit.Parameters.AddWithValue("@target", id);
        await using var reader = await audit.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        Assert.Equal("UserCreated", reader.GetString(0));
        Assert.True(reader.IsDBNull(1));
        Assert.Equal("Supervisor", reader.GetString(2));
        Assert.True(reader.GetBoolean(4));
        Assert.True(await reader.ReadAsync(ct));
        Assert.Equal("AccessChanged", reader.GetString(0));
        Assert.Equal("Supervisor", reader.GetString(1));
        Assert.Equal("Manager", reader.GetString(2));
        Assert.True(reader.GetBoolean(3));
        Assert.False(reader.GetBoolean(4));
        Assert.True(await reader.ReadAsync(ct));
        Assert.Equal("AccessChanged", reader.GetString(0));
        Assert.True(await reader.ReadAsync(ct));
        Assert.Equal("PasswordReset", reader.GetString(0));
        for (var i = 1; i < 5; i++) Assert.True(reader.IsDBNull(i));
        Assert.False(await reader.ReadAsync(ct));
    }

    [Fact]
    public async Task AuditFailureRollsBackEveryUserLifecycleMutation()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        var ct = CancellationToken.None;
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(connection, TimeSpan.FromMinutes(2), ct);
        var users = new LocalUsers(database.ConnectionString);
        const string original = "Original-test-password-1";
        const string replacement = "Replacement-test-password-2";
        await users.CreateAdminAsync("admin", original, ct);
        var admin = (await users.VerifyAsync("admin", original, ct))!.Value;
        var id = await users.CreateAsync(admin.Id, "supervisor", original, "Supervisor", ct);
        var session = (await users.VerifyAsync("supervisor", original, ct))!.Value;

        await using var trigger = new SqlCommand("""
            CREATE TRIGGER dbo.TestRejectUserAudit ON dbo.AdministrationUserAudit
            AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                THROW 51000, 'Test audit failure', 1;
            END;
            """, connection);
        await trigger.ExecuteNonQueryAsync(ct);

        var createError = await Assert.ThrowsAsync<SqlException>(
            () => users.CreateAsync(admin.Id, "uncommitted", original, "Supervisor", ct));
        Assert.Equal(51000, createError.Number);
        var accessError = await Assert.ThrowsAsync<SqlException>(
            () => users.ChangeAccessAsync(admin.Id, id, "Manager", false, ct));
        Assert.Equal(51000, accessError.Number);
        Assert.True(await users.IsActiveAsync(id, "Supervisor", session.SessionVersion, ct));
        var passwordError = await Assert.ThrowsAsync<SqlException>(
            () => users.ResetPasswordAsync(admin.Id, id, replacement, ct));
        Assert.Equal(51000, passwordError.Number);

        Assert.Equal(2, (await users.ListAsync(ct)).Count);
        Assert.Null(await users.VerifyAsync("uncommitted", original, ct));
        Assert.True(await users.IsActiveAsync(id, "Supervisor", session.SessionVersion, ct));
        Assert.Null(await users.VerifyAsync("supervisor", replacement, ct));
        var verified = (await users.VerifyAsync("supervisor", original, ct))!.Value;
        Assert.Equal(session.SessionVersion, verified.SessionVersion);
        await using var audit = new SqlCommand("SELECT COUNT(*) FROM dbo.AdministrationUserAudit", connection);
        Assert.Equal(1, (int)(await audit.ExecuteScalarAsync(ct) ?? 0));
    }

    [Fact]
    public async Task AuditHistoryIsBoundedOrderedAndFiltered()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        var ct = CancellationToken.None;
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(connection, TimeSpan.FromMinutes(2), ct);
        var users = new LocalUsers(database.ConnectionString);
        const string password = "Original-test-password-1";
        await users.CreateAdminAsync("admin", password, ct);
        var admin = (await users.VerifyAsync("admin", password, ct))!.Value;
        var first = await users.CreateAsync(admin.Id, "first", password, "Supervisor", ct);
        var second = await users.CreateAsync(admin.Id, "second", password, "Manager", ct);
        Assert.True(await users.ChangeAccessAsync(admin.Id, first, "Manager", false, ct));

        var page = await users.ReadAuditAsync(null, null, 1, ct);
        Assert.Equal(2, page.Length);
        Assert.Equal("AccessChanged", page[0].ActionCode);
        Assert.Equal(first, page[0].TargetUserId);
        Assert.Equal(admin.Id, page[0].ActorUserId);
        Assert.Equal(DateTimeKind.Utc, page[0].OccurredAtUtc.Kind);
        var next = await users.ReadAuditAsync(null, page[0].AuditId, 2, ct);
        Assert.Equal(2, next.Length);
        Assert.Equal(second, next[0].TargetUserId);
        Assert.Equal(first, next[1].TargetUserId);
        Assert.True(next[0].AuditId > next[1].AuditId);
        var filtered = await users.ReadAuditAsync(first, null, 25, ct);
        Assert.Equal(2, filtered.Length);
        Assert.All(filtered, entry => Assert.Equal(first, entry.TargetUserId));
        Assert.Empty(await users.ReadAuditAsync(Guid.NewGuid(), null, 25, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => users.ReadAuditAsync(null, null, 101, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => users.ReadAuditAsync(null, 0, 25, ct));
    }
}
