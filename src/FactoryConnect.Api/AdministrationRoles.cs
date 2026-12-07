using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class AdministrationRoles
{
    internal static void MapAdministrationRoles(this WebApplication app)
    {
        app.MapGet("/api/admin/v1/roles", async (int? page, int? pageSize, IConfiguration config, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var number = page ?? 1;
            var size = pageSize ?? 50;
            if (number < 1 || number > 1000000 || size < 1 || size > 100)
                return Results.BadRequest();
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                await using var db = new SqlConnection(connection);
                await db.OpenAsync(http.RequestAborted);
                await using var cmd = new SqlCommand("""
                    SELECT RoleId, RoleName, IsSystem, IsActive
                    FROM dbo.AdministrationRole
                    ORDER BY RoleName, RoleId
                    OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY
                    """, db);
                cmd.Parameters.Add("@offset", System.Data.SqlDbType.Int).Value = (number - 1) * size;
                cmd.Parameters.Add("@size", System.Data.SqlDbType.Int).Value = size + 1;
                var rows = new List<RoleSummary>();
                await using var reader = await cmd.ExecuteReaderAsync(http.RequestAborted);
                while (await reader.ReadAsync(http.RequestAborted))
                    rows.Add(new RoleSummary(reader.GetGuid(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3)));
                return Results.Ok(new { page = number, pageSize = size, hasMore = rows.Count > size, items = rows.Take(size).ToArray() });
            }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).RequireAuthorization("AdministratorWrite");

        app.MapGet("/api/admin/v1/permissions", async (IConfiguration config, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var connection = LocalUsers.ConnectionString(config);
            if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
            try
            {
                await using var db = new SqlConnection(connection);
                await db.OpenAsync(http.RequestAborted);
                await using var cmd = new SqlCommand("SELECT PermissionCode FROM dbo.AdministrationPermission ORDER BY PermissionCode", db);
                var items = new List<string>();
                await using var reader = await cmd.ExecuteReaderAsync(http.RequestAborted);
                while (await reader.ReadAsync(http.RequestAborted)) items.Add(reader.GetString(0));
                return Results.Ok(items);
            }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).RequireAuthorization("AdministratorWrite");
    }

    internal sealed record RoleSummary(Guid RoleId, string RoleName, bool IsSystem, bool IsActive);
}
