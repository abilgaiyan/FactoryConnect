using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api;

internal static class AdministrationRoles
{
    internal static void MapAdministrationRoles(this WebApplication app)
    {
        app.MapGet("/api/admin/v1/roles", async (int? page, int? pageSize, string? search, bool? active, IConfiguration config, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var number = page ?? 1;
            var size = pageSize ?? 50;
            if (number < 1 || number > 1000000 || size < 1 || size > 100 || search?.Length > 200)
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
                    WHERE (@active IS NULL OR IsActive=@active) AND (@search IS NULL OR CHARINDEX(@search, RoleName COLLATE Latin1_General_100_CI_AS) > 0)
                    ORDER BY RoleName, RoleId
                    OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY
                    """, db);
                cmd.Parameters.Add("@offset", System.Data.SqlDbType.Int).Value = (number - 1) * size;
                cmd.Parameters.Add("@size", System.Data.SqlDbType.Int).Value = size + 1;
                AddCatalogFilters(cmd, search, active);
                var rows = new List<RoleSummary>();
                await using var reader = await cmd.ExecuteReaderAsync(http.RequestAborted);
                while (await reader.ReadAsync(http.RequestAborted))
                    rows.Add(new RoleSummary(reader.GetGuid(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3)));
                return Results.Ok(new { page = number, pageSize = size, hasMore = rows.Count > size, items = rows.Take(size).ToArray() });
            }
            catch (SqlException) { return Results.Problem(statusCode: 503); }
        }).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();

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
        }).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPost("/api/admin/v1/roles", (RoleWrite request, IConfiguration config, HttpContext http) =>
            WriteRole(null, request, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPut("/api/admin/v1/roles/{roleId:guid}", (Guid roleId, RoleWrite request, IConfiguration config, HttpContext http) =>
            WriteRole(roleId, request, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPut("/api/admin/v1/roles/{roleId:guid}/permissions", (Guid roleId, PermissionWrite request, IConfiguration config, HttpContext http) =>
            ReplacePermissions(roleId, request, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPut("/api/admin/v1/users/{userId:guid}/roles/{roleId:guid}", (Guid userId, Guid roleId, IConfiguration config, HttpContext http) =>
            ChangeUserRole(userId, roleId, true, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapDelete("/api/admin/v1/users/{userId:guid}/roles/{roleId:guid}", (Guid userId, Guid roleId, IConfiguration config, HttpContext http) =>
            ChangeUserRole(userId, roleId, false, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/users/{userId:guid}/roles", (Guid userId, IConfiguration config, HttpContext http) =>
            ReadAssignments(userId, true, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/roles/{roleId:guid}/permissions", (Guid roleId, IConfiguration config, HttpContext http) =>
            ReadAssignments(roleId, false, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/audit/organization", (int? page, int? pageSize, IConfiguration config, HttpContext http) =>
            ReadAdditionalAudit(page, pageSize, true, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/audit/machine-access", (int? page, int? pageSize, IConfiguration config, HttpContext http) =>
            ReadAdditionalAudit(page, pageSize, false, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/audit", ReadAudit).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/organization/companies", (int? page, int? pageSize, Guid? parentId, string? search, bool? active, IConfiguration config, HttpContext http) =>
            ReadOrganization(page, pageSize, parentId, search, active, "SELECT CompanyId,CAST(NULL AS uniqueidentifier),Code,DisplayName,IsActive FROM dbo.OrganizationCompany WHERE @parent IS NULL AND (@active IS NULL OR IsActive=@active) AND (@search IS NULL OR CHARINDEX(@search, Code COLLATE Latin1_General_100_CI_AS)>0 OR CHARINDEX(@search, DisplayName COLLATE Latin1_General_100_CI_AS)>0) ORDER BY Code,CompanyId OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", false, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/organization/sites", (int? page, int? pageSize, Guid? parentId, string? search, bool? active, IConfiguration config, HttpContext http) =>
            ReadOrganization(page, pageSize, parentId, search, active, "SELECT SiteId,CompanyId,Code,DisplayName,IsActive FROM dbo.OrganizationSite WHERE (@parent IS NULL OR CompanyId=@parent) AND (@active IS NULL OR IsActive=@active) AND (@search IS NULL OR CHARINDEX(@search, Code COLLATE Latin1_General_100_CI_AS)>0 OR CHARINDEX(@search, DisplayName COLLATE Latin1_General_100_CI_AS)>0) ORDER BY Code,SiteId OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", true, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/organization/departments", (int? page, int? pageSize, Guid? parentId, string? search, bool? active, IConfiguration config, HttpContext http) =>
            ReadOrganization(page, pageSize, parentId, search, active, "SELECT DepartmentId,SiteId,Code,DisplayName,IsActive FROM dbo.OrganizationDepartment WHERE (@parent IS NULL OR SiteId=@parent) AND (@active IS NULL OR IsActive=@active) AND (@search IS NULL OR CHARINDEX(@search, Code COLLATE Latin1_General_100_CI_AS)>0 OR CHARINDEX(@search, DisplayName COLLATE Latin1_General_100_CI_AS)>0) ORDER BY Code,DepartmentId OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", true, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/organization/production-lines", (int? page, int? pageSize, Guid? parentId, string? search, bool? active, IConfiguration config, HttpContext http) =>
            ReadOrganization(page, pageSize, parentId, search, active, "SELECT ProductionLineId,DepartmentId,Code,DisplayName,IsActive FROM dbo.OrganizationProductionLine WHERE (@parent IS NULL OR DepartmentId=@parent) AND (@active IS NULL OR IsActive=@active) AND (@search IS NULL OR CHARINDEX(@search, Code COLLATE Latin1_General_100_CI_AS)>0 OR CHARINDEX(@search, DisplayName COLLATE Latin1_General_100_CI_AS)>0) ORDER BY Code,ProductionLineId OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", true, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/organization/machines", (int? page, int? pageSize, Guid? parentId, string? search, bool? active, IConfiguration config, HttpContext http) =>
            ReadOrganization(page, pageSize, parentId, search, active, "SELECT MachineId,ProductionLineId,Code,DisplayName,IsActive FROM dbo.OrganizationMachine WHERE (@parent IS NULL OR ProductionLineId=@parent) AND (@active IS NULL OR IsActive=@active) AND (@search IS NULL OR CHARINDEX(@search, Code COLLATE Latin1_General_100_CI_AS)>0 OR CHARINDEX(@search, DisplayName COLLATE Latin1_General_100_CI_AS)>0) ORDER BY Code,MachineId OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", true, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPost("/api/admin/v1/organization/companies", (OrganizationWrite request, IConfiguration config, HttpContext http) =>
            WriteOrganization(null, request, "INSERT dbo.OrganizationCompany (CompanyId,Code,DisplayName,IsActive) VALUES (@id,@code,@name,@active)", "UPDATE dbo.OrganizationCompany SET Code=@code,DisplayName=@name,IsActive=@active WHERE CompanyId=@id", false, false, "Company", config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPut("/api/admin/v1/organization/companies/{id:guid}", (Guid id, OrganizationWrite request, IConfiguration config, HttpContext http) =>
            WriteOrganization(id, request, "INSERT dbo.OrganizationCompany (CompanyId,Code,DisplayName,IsActive) VALUES (@id,@code,@name,@active)", "UPDATE dbo.OrganizationCompany SET Code=@code,DisplayName=@name,IsActive=@active WHERE CompanyId=@id", false, false, "Company", config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPost("/api/admin/v1/organization/sites", (OrganizationWrite request, IConfiguration config, HttpContext http) =>
            WriteOrganization(null, request, "INSERT dbo.OrganizationSite (SiteId,CompanyId,Code,DisplayName,IsActive) VALUES (@id,@parent,@code,@name,@active)", "UPDATE dbo.OrganizationSite SET Code=@code,DisplayName=@name,IsActive=@active WHERE SiteId=@id AND CompanyId=@parent", true, false, "Site", config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPut("/api/admin/v1/organization/sites/{id:guid}", (Guid id, OrganizationWrite request, IConfiguration config, HttpContext http) =>
            WriteOrganization(id, request, "INSERT dbo.OrganizationSite (SiteId,CompanyId,Code,DisplayName,IsActive) VALUES (@id,@parent,@code,@name,@active)", "UPDATE dbo.OrganizationSite SET Code=@code,DisplayName=@name,IsActive=@active WHERE SiteId=@id AND CompanyId=@parent", true, false, "Site", config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPost("/api/admin/v1/organization/departments", (OrganizationWrite request, IConfiguration config, HttpContext http) =>
            WriteOrganization(null, request, "INSERT dbo.OrganizationDepartment (DepartmentId,SiteId,Code,DisplayName,IsActive) VALUES (@id,@parent,@code,@name,@active)", "UPDATE dbo.OrganizationDepartment SET Code=@code,DisplayName=@name,IsActive=@active WHERE DepartmentId=@id AND SiteId=@parent", true, false, "Department", config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPut("/api/admin/v1/organization/departments/{id:guid}", (Guid id, OrganizationWrite request, IConfiguration config, HttpContext http) =>
            WriteOrganization(id, request, "INSERT dbo.OrganizationDepartment (DepartmentId,SiteId,Code,DisplayName,IsActive) VALUES (@id,@parent,@code,@name,@active)", "UPDATE dbo.OrganizationDepartment SET Code=@code,DisplayName=@name,IsActive=@active WHERE DepartmentId=@id AND SiteId=@parent", true, false, "Department", config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPost("/api/admin/v1/organization/production-lines", (OrganizationWrite request, IConfiguration config, HttpContext http) =>
            WriteOrganization(null, request, "INSERT dbo.OrganizationProductionLine (ProductionLineId,DepartmentId,Code,DisplayName,IsActive) VALUES (@id,@parent,@code,@name,@active)", "UPDATE dbo.OrganizationProductionLine SET Code=@code,DisplayName=@name,IsActive=@active WHERE ProductionLineId=@id AND DepartmentId=@parent", true, false, "ProductionLine", config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPut("/api/admin/v1/organization/production-lines/{id:guid}", (Guid id, OrganizationWrite request, IConfiguration config, HttpContext http) =>
            WriteOrganization(id, request, "INSERT dbo.OrganizationProductionLine (ProductionLineId,DepartmentId,Code,DisplayName,IsActive) VALUES (@id,@parent,@code,@name,@active)", "UPDATE dbo.OrganizationProductionLine SET Code=@code,DisplayName=@name,IsActive=@active WHERE ProductionLineId=@id AND DepartmentId=@parent", true, false, "ProductionLine", config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPost("/api/admin/v1/organization/machines", (OrganizationWrite request, IConfiguration config, HttpContext http) =>
            WriteOrganization(null, request, "INSERT dbo.OrganizationMachine (MachineId,ProductionLineId,Code,DisplayName,IsActive) VALUES (@id,@parent,@code,@name,@active)", "UPDATE dbo.OrganizationMachine SET Code=@code,DisplayName=@name,IsActive=@active WHERE MachineId=@id AND ProductionLineId=@parent", true, true, "Machine", config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPut("/api/admin/v1/organization/machines/{id:guid}", (Guid id, OrganizationWrite request, IConfiguration config, HttpContext http) =>
            WriteOrganization(id, request, "INSERT dbo.OrganizationMachine (MachineId,ProductionLineId,Code,DisplayName,IsActive) VALUES (@id,@parent,@code,@name,@active)", "UPDATE dbo.OrganizationMachine SET Code=@code,DisplayName=@name,IsActive=@active WHERE MachineId=@id AND ProductionLineId=@parent", true, true, "Machine", config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapPut("/api/admin/v1/users/{userId:guid}/machines/{machineId:guid}", (Guid userId, Guid machineId, IConfiguration config, HttpContext http) =>
            ChangeMachineAccess(userId, machineId, true, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapDelete("/api/admin/v1/users/{userId:guid}/machines/{machineId:guid}", (Guid userId, Guid machineId, IConfiguration config, HttpContext http) =>
            ChangeMachineAccess(userId, machineId, false, config, http)).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
        app.MapGet("/api/admin/v1/users/{userId:guid}/machines", ReadMachineAccess).RequireAuthorization("AdministratorWrite").ExcludeFromDescription();
    }

    private static async Task<IResult> ReadMachineAccess(Guid userId, int? page, int? pageSize, IConfiguration config, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var number = page ?? 1;
        var size = pageSize ?? 50;
        if (userId == Guid.Empty || number < 1 || number > 1000000 || size < 1 || size > 100)
            return Results.BadRequest();
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, http.RequestAborted);
            await using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.LocalUser WHERE UserId=@user", db, tx);
            cmd.Parameters.Add("@user", System.Data.SqlDbType.UniqueIdentifier).Value = userId;
            if (await cmd.ExecuteScalarAsync(http.RequestAborted) is not 1) return Results.NotFound();
            cmd.CommandText = """
                SELECT m.MachineId,m.ProductionLineId,m.Code,m.DisplayName,m.IsActive,g.GrantedByUserId,g.GrantedAtUtc
                FROM dbo.AdministrationUserMachine g
                JOIN dbo.OrganizationMachine m ON m.MachineId=g.MachineId
                WHERE g.UserId=@user
                ORDER BY m.Code,m.MachineId
                OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY
                """;
            cmd.Parameters.Add("@offset", System.Data.SqlDbType.Int).Value = (number - 1) * size;
            cmd.Parameters.Add("@size", System.Data.SqlDbType.Int).Value = size + 1;
            var rows = new List<MachineAccessSummary>();
            await using (var reader = await cmd.ExecuteReaderAsync(http.RequestAborted))
            {
                while (await reader.ReadAsync(http.RequestAborted))
                    rows.Add(new MachineAccessSummary(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                        reader.GetString(3), reader.GetBoolean(4), reader.GetGuid(5), DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc)));
            }
            await tx.CommitAsync(http.RequestAborted);
            return Results.Ok(new { page = number, pageSize = size, hasMore = rows.Count > size, items = rows.Take(size).ToArray() });
        }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    internal sealed record MachineAccessSummary(Guid MachineId, Guid ProductionLineId, string Code, string DisplayName,
        bool IsActive, Guid GrantedByUserId, DateTime GrantedAtUtc);

    private static async Task<IResult> ChangeMachineAccess(Guid userId, Guid machineId, bool assigned, IConfiguration config, HttpContext http)
    {
        if (http.Request.Headers["X-FC-Request"] != "write-machine-access" || userId == Guid.Empty || machineId == Guid.Empty)
            return Results.BadRequest();
        if (!Guid.TryParse(http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var actor))
            return Results.Forbid();
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, http.RequestAborted);
            await using var cmd = new SqlCommand("""
                IF NOT EXISTS (SELECT 1 FROM dbo.LocalUser WITH (UPDLOCK,HOLDLOCK) WHERE UserId=@actor AND IsActive=1 AND RoleName=N'Administrator')
                    SELECT -1;
                ELSE IF NOT EXISTS (SELECT 1 FROM dbo.LocalUser WITH (UPDLOCK,HOLDLOCK) WHERE UserId=@user AND (@assigned=0 OR IsActive=1))
                    OR NOT EXISTS (SELECT 1 FROM dbo.OrganizationMachine WITH (UPDLOCK,HOLDLOCK) WHERE MachineId=@machine AND (@assigned=0 OR IsActive=1))
                    SELECT -2;
                ELSE
                BEGIN
                    DECLARE @changed int=0;
                    IF @assigned=1
                    BEGIN
                        INSERT dbo.AdministrationUserMachine (UserId,MachineId,GrantedByUserId)
                        SELECT @user,@machine,@actor
                        WHERE NOT EXISTS (SELECT 1 FROM dbo.AdministrationUserMachine WITH (UPDLOCK,HOLDLOCK) WHERE UserId=@user AND MachineId=@machine);
                        SET @changed=@@ROWCOUNT;
                    END
                    ELSE
                    BEGIN
                        DELETE dbo.AdministrationUserMachine WHERE UserId=@user AND MachineId=@machine;
                        SET @changed=@@ROWCOUNT;
                    END;
                    IF @changed=1
                    BEGIN
                        UPDATE dbo.LocalUser SET SessionVersion=NEWID() WHERE UserId=@user;
                        INSERT dbo.AdministrationMachineAudit (ActorUserId,TargetUserId,MachineId,IsAssigned)
                        VALUES (@actor,@user,@machine,@assigned);
                    END;
                    SELECT @changed;
                END;
                """, db, tx);
            cmd.Parameters.Add("@actor", System.Data.SqlDbType.UniqueIdentifier).Value = actor;
            cmd.Parameters.Add("@user", System.Data.SqlDbType.UniqueIdentifier).Value = userId;
            cmd.Parameters.Add("@machine", System.Data.SqlDbType.UniqueIdentifier).Value = machineId;
            cmd.Parameters.Add("@assigned", System.Data.SqlDbType.Bit).Value = assigned;
            var result = await cmd.ExecuteScalarAsync(http.RequestAborted);
            if (result is -1) return Results.Forbid();
            if (result is -2) return Results.Conflict(new { error = "User or machine missing or inactive." });
            if (result is not (0 or 1)) return Results.Problem(statusCode: 503);
            await tx.CommitAsync(http.RequestAborted);
            return Results.NoContent();
        }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    internal sealed record OrganizationWrite(Guid? Id, Guid? ParentId, string? Code, string? DisplayName, bool IsActive);

    private static async Task<IResult> WriteOrganization(Guid? id, OrganizationWrite request, string insertSql, string updateSql, bool hasParent, bool machine, string entityType, IConfiguration config, HttpContext http)
    {
        if (http.Request.Headers["X-FC-Request"] != "write-organization") return Results.BadRequest();
        var code = request.Code?.Trim();
        var name = request.DisplayName?.Trim();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 64 || string.IsNullOrWhiteSpace(name) || name.Length > 200 ||
            hasParent != request.ParentId.HasValue || request.ParentId == Guid.Empty || request.Id == Guid.Empty ||
            id == Guid.Empty || (id.HasValue && request.Id.HasValue && id != request.Id) ||
            (!id.HasValue && machine && !request.Id.HasValue))
            return Results.BadRequest();
        var key = id ?? request.Id ?? Guid.NewGuid();
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, http.RequestAborted);
            await using var cmd = new SqlCommand(id.HasValue ? updateSql : insertSql, db, tx);
            cmd.Parameters.Add("@id", System.Data.SqlDbType.UniqueIdentifier).Value = key;
            cmd.Parameters.Add("@parent", System.Data.SqlDbType.UniqueIdentifier).Value = (object?)request.ParentId ?? DBNull.Value;
            cmd.Parameters.Add("@code", System.Data.SqlDbType.NVarChar, 64).Value = code;
            cmd.Parameters.Add("@name", System.Data.SqlDbType.NVarChar, 200).Value = name;
            cmd.Parameters.Add("@active", System.Data.SqlDbType.Bit).Value = request.IsActive;
            if (await cmd.ExecuteNonQueryAsync(http.RequestAborted) != 1)
                return Results.Conflict(new { error = "Master missing or parent change not supported." });
            var actor = http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (!Guid.TryParse(actor, out var actorId)) return Results.Forbid();
            await using var audit = new SqlCommand("""
                INSERT dbo.OrganizationAudit (ActorUserId,EntityType,EntityId,ActionCode,ParentId,Code,DisplayName,IsActive)
                VALUES (@actor,@type,@id,@action,@parent,@code,@name,@active)
                """, db, tx);
            audit.Parameters.Add("@actor", System.Data.SqlDbType.UniqueIdentifier).Value = actorId;
            audit.Parameters.Add("@type", System.Data.SqlDbType.NVarChar, 32).Value = entityType;
            audit.Parameters.Add("@id", System.Data.SqlDbType.UniqueIdentifier).Value = key;
            audit.Parameters.Add("@action", System.Data.SqlDbType.NVarChar, 16).Value = id.HasValue ? "Update" : "Create";
            audit.Parameters.Add("@parent", System.Data.SqlDbType.UniqueIdentifier).Value = (object?)request.ParentId ?? DBNull.Value;
            audit.Parameters.Add("@code", System.Data.SqlDbType.NVarChar, 64).Value = code;
            audit.Parameters.Add("@name", System.Data.SqlDbType.NVarChar, 200).Value = name;
            audit.Parameters.Add("@active", System.Data.SqlDbType.Bit).Value = request.IsActive;
            await audit.ExecuteNonQueryAsync(http.RequestAborted);
            await tx.CommitAsync(http.RequestAborted);
            return Results.Ok(new OrganizationSummary(key, request.ParentId, code, name, request.IsActive));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627 or 547)
        { return Results.Conflict(new { error = "Duplicate identity or code, or invalid parent." }); }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    private static async Task<IResult> ReadOrganization(int? page, int? pageSize, Guid? parentId, string? search, bool? active, string sql, bool hasParent, IConfiguration config, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var number = page ?? 1;
        var size = pageSize ?? 50;
        if (number < 1 || number > 1000000 || size < 1 || size > 100 || (!hasParent && parentId.HasValue) || search?.Length > 200)
            return Results.BadRequest();
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var cmd = new SqlCommand(sql, db);
            cmd.Parameters.Add("@parent", System.Data.SqlDbType.UniqueIdentifier).Value = (object?)parentId ?? DBNull.Value;
            cmd.Parameters.Add("@offset", System.Data.SqlDbType.Int).Value = (number - 1) * size;
            cmd.Parameters.Add("@size", System.Data.SqlDbType.Int).Value = size + 1;
            AddCatalogFilters(cmd, search, active);
            var rows = new List<OrganizationSummary>();
            await using var reader = await cmd.ExecuteReaderAsync(http.RequestAborted);
            while (await reader.ReadAsync(http.RequestAborted))
                rows.Add(new OrganizationSummary(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1),
                    reader.GetString(2), reader.GetString(3), reader.GetBoolean(4)));
            return Results.Ok(new { page = number, pageSize = size, hasMore = rows.Count > size, items = rows.Take(size).ToArray() });
        }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    private static void AddCatalogFilters(SqlCommand cmd, string? search, bool? active)
    {
        cmd.Parameters.Add("@search", System.Data.SqlDbType.NVarChar, 200).Value = string.IsNullOrWhiteSpace(search) ? DBNull.Value : search.Trim();
        cmd.Parameters.Add("@active", System.Data.SqlDbType.Bit).Value = (object?)active ?? DBNull.Value;
    }

    internal sealed record OrganizationSummary(Guid Id, Guid? ParentId, string Code, string DisplayName, bool IsActive);

    private static async Task<IResult> ReadAdditionalAudit(int? page, int? pageSize, bool organization, IConfiguration config, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var number = page ?? 1;
        var size = pageSize ?? 50;
        if (number < 1 || number > 1000000 || size < 1 || size > 100) return Results.BadRequest();
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var cmd = new SqlCommand(organization ? """
                SELECT AuditId,OccurredAtUtc,ActorUserId,EntityType,EntityId,ActionCode,ParentId,Code,DisplayName,IsActive
                FROM dbo.OrganizationAudit ORDER BY AuditId DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY
                """ : """
                SELECT AuditId,OccurredAtUtc,ActorUserId,TargetUserId,MachineId,IsAssigned
                FROM dbo.AdministrationMachineAudit ORDER BY AuditId DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY
                """, db);
            cmd.Parameters.Add("@offset", System.Data.SqlDbType.Int).Value = (number - 1) * size;
            cmd.Parameters.Add("@size", System.Data.SqlDbType.Int).Value = size + 1;
            var rows = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync(http.RequestAborted);
            while (await reader.ReadAsync(http.RequestAborted))
            {
                var auditId = reader.GetInt64(0);
                var occurredAtUtc = DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc);
                var actorUserId = reader.GetGuid(2);
                if (organization)
                    rows.Add(new { auditId, occurredAtUtc, actorUserId, entityType = reader.GetString(3), entityId = reader.GetGuid(4),
                        actionCode = reader.GetString(5), parentId = reader.IsDBNull(6) ? (Guid?)null : reader.GetGuid(6),
                        code = reader.GetString(7), displayName = reader.GetString(8), isActive = reader.GetBoolean(9) });
                else
                    rows.Add(new { auditId, occurredAtUtc, actorUserId, targetUserId = reader.GetGuid(3), machineId = reader.GetGuid(4), isAssigned = reader.GetBoolean(5) });
            }
            return Results.Ok(new { page = number, pageSize = size, hasMore = rows.Count > size, items = rows.Take(size).ToArray() });
        }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    private static async Task<IResult> ReadAudit(int? page, int? pageSize, Guid? roleId, Guid? targetUserId, IConfiguration config, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var number = page ?? 1;
        var size = pageSize ?? 50;
        if (number < 1 || number > 1000000 || size < 1 || size > 100) return Results.BadRequest();
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var cmd = new SqlCommand("""
                SELECT AuditId,OccurredAtUtc,ActorUserId,ActionCode,RoleId,TargetUserId,Details
                FROM dbo.AdministrationAudit
                WHERE (@role IS NULL OR RoleId=@role)
                  AND (@user IS NULL OR TargetUserId=@user)
                ORDER BY AuditId DESC
                OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY
                """, db);
            cmd.Parameters.Add("@role", System.Data.SqlDbType.UniqueIdentifier).Value = (object?)roleId ?? DBNull.Value;
            cmd.Parameters.Add("@user", System.Data.SqlDbType.UniqueIdentifier).Value = (object?)targetUserId ?? DBNull.Value;
            cmd.Parameters.Add("@offset", System.Data.SqlDbType.Int).Value = (number - 1) * size;
            cmd.Parameters.Add("@size", System.Data.SqlDbType.Int).Value = size + 1;
            var rows = new List<AuditSummary>();
            await using var reader = await cmd.ExecuteReaderAsync(http.RequestAborted);
            while (await reader.ReadAsync(http.RequestAborted))
                rows.Add(new AuditSummary(reader.GetInt64(0), DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc),
                    reader.GetGuid(2), reader.GetString(3), reader.GetGuid(4),
                    reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.GetString(6)));
            return Results.Ok(new { page = number, pageSize = size, hasMore = rows.Count > size, items = rows.Take(size).ToArray() });
        }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    internal sealed record AuditSummary(long AuditId, DateTime OccurredAtUtc, Guid ActorUserId, string ActionCode, Guid RoleId, Guid? TargetUserId, string Details);

    private static async Task<IResult> ReadAssignments(Guid id, bool userRoles, IConfiguration config, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, http.RequestAborted);
            await using var cmd = new SqlCommand(userRoles
                ? "SELECT COUNT(*) FROM dbo.LocalUser WHERE UserId=@id"
                : "SELECT COUNT(*) FROM dbo.AdministrationRole WHERE RoleId=@id", db, tx);
            cmd.Parameters.Add("@id", System.Data.SqlDbType.UniqueIdentifier).Value = id;
            if (await cmd.ExecuteScalarAsync(http.RequestAborted) is not 1) return Results.NotFound();
            cmd.CommandText = userRoles
                ? "SELECT r.RoleId,r.RoleName,r.IsSystem,r.IsActive FROM dbo.AdministrationUserRole ur JOIN dbo.AdministrationRole r ON r.RoleId=ur.RoleId WHERE ur.UserId=@id ORDER BY r.RoleName,r.RoleId"
                : "SELECT PermissionCode FROM dbo.AdministrationRolePermission WHERE RoleId=@id ORDER BY PermissionCode";
            var roles = new List<RoleSummary>();
            var permissions = new List<string>();
            await using (var reader = await cmd.ExecuteReaderAsync(http.RequestAborted))
            {
                while (await reader.ReadAsync(http.RequestAborted))
                {
                    if (userRoles) roles.Add(new RoleSummary(reader.GetGuid(0),reader.GetString(1),reader.GetBoolean(2),reader.GetBoolean(3)));
                    else permissions.Add(reader.GetString(0));
                }
            }
            await tx.CommitAsync(http.RequestAborted);
            return userRoles ? Results.Ok(roles) : Results.Ok(permissions);
        }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    private static async Task<IResult> ChangeUserRole(Guid userId, Guid roleId, bool assigned, IConfiguration config, HttpContext http)
    {
        if (http.Request.Headers["X-FC-Request"] != "write-user-role") return Results.BadRequest();
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, http.RequestAborted);
            await using var cmd = new SqlCommand("""
                SELECT COUNT(*) FROM dbo.LocalUser WITH (UPDLOCK,HOLDLOCK)
                WHERE UserId=@user
                """, db, tx);
            cmd.Parameters.Add("@user", System.Data.SqlDbType.UniqueIdentifier).Value = userId;
            cmd.Parameters.Add("@role", System.Data.SqlDbType.UniqueIdentifier).Value = roleId;
            if (await cmd.ExecuteScalarAsync(http.RequestAborted) is not 1) return Results.NotFound();
            cmd.CommandText = "SELECT COUNT(*) FROM dbo.AdministrationRole WITH (UPDLOCK,HOLDLOCK) WHERE RoleId=@role AND IsSystem=0 AND (@assigned=0 OR IsActive=1)";
            cmd.Parameters.Add("@assigned", System.Data.SqlDbType.Bit).Value = assigned;
            if (await cmd.ExecuteScalarAsync(http.RequestAborted) is not 1)
                return Results.Conflict(new { error = "Role missing, protected or inactive." });
            cmd.CommandText = assigned
                ? "INSERT dbo.AdministrationUserRole (UserId,RoleId) SELECT @user,@role WHERE NOT EXISTS (SELECT 1 FROM dbo.AdministrationUserRole WHERE UserId=@user AND RoleId=@role)"
                : "DELETE dbo.AdministrationUserRole WHERE UserId=@user AND RoleId=@role";
            if (await cmd.ExecuteNonQueryAsync(http.RequestAborted) > 0)
            {
                cmd.CommandText = "UPDATE dbo.LocalUser SET SessionVersion=NEWID() WHERE UserId=@user";
                await cmd.ExecuteNonQueryAsync(http.RequestAborted);
                await AuditAsync(db, tx, http, assigned ? "AssignRole" : "RemoveRole", roleId, userId, string.Empty);
            }
            await tx.CommitAsync(http.RequestAborted);
            return Results.NoContent();
        }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    internal sealed record PermissionWrite(string[]? PermissionCodes);

    private static async Task<IResult> ReplacePermissions(Guid roleId, PermissionWrite request, IConfiguration config, HttpContext http)
    {
        if (http.Request.Headers["X-FC-Request"] != "write-role-permissions") return Results.BadRequest();
        var codes = request.PermissionCodes;
        if (codes is null || codes.Length > 2 ||
            codes.Any(c => c is not ("OperationalRead" or "SupervisorWrite")) ||
            codes.Distinct(StringComparer.Ordinal).Count() != codes.Length)
            return Results.BadRequest();
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, http.RequestAborted);
            await using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.AdministrationRole WITH (UPDLOCK,HOLDLOCK) WHERE RoleId=@id AND IsSystem=0", db, tx);
            cmd.Parameters.Add("@id", System.Data.SqlDbType.UniqueIdentifier).Value = roleId;
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync(http.RequestAborted), System.Globalization.CultureInfo.InvariantCulture) != 1)
                return Results.Conflict(new { error = "Role missing or protected system role." });
            cmd.CommandText = "DELETE dbo.AdministrationRolePermission WHERE RoleId=@id";
            await cmd.ExecuteNonQueryAsync(http.RequestAborted);
            cmd.CommandText = "INSERT dbo.AdministrationRolePermission (RoleId,PermissionCode) VALUES (@id,@code)";
            var parameter = cmd.Parameters.Add("@code", System.Data.SqlDbType.NVarChar, 64);
            foreach (var code in codes)
            {
                parameter.Value = code;
                await cmd.ExecuteNonQueryAsync(http.RequestAborted);
            }
            await AuditAsync(db, tx, http, "ReplacePermissions", roleId, null, string.Join(",", codes));
            await tx.CommitAsync(http.RequestAborted);
            return Results.Ok(new { roleId, permissionCodes = codes });
        }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    internal sealed record RoleWrite(string? RoleName, bool IsActive);

    private static async Task<IResult> WriteRole(Guid? roleId, RoleWrite request, IConfiguration config, HttpContext http)
    {
        if (http.Request.Headers["X-FC-Request"] != "write-role") return Results.BadRequest();
        var name = request.RoleName?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64) return Results.BadRequest();
        var connection = LocalUsers.ConnectionString(config);
        if (string.IsNullOrWhiteSpace(connection)) return Results.Problem(statusCode: 503);
        try
        {
            await using var db = new SqlConnection(connection);
            await db.OpenAsync(http.RequestAborted);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, http.RequestAborted);
            var id = roleId ?? Guid.NewGuid();
            await using var cmd = new SqlCommand(roleId.HasValue
                ? "UPDATE dbo.AdministrationRole SET RoleName=@name, IsActive=@active WHERE RoleId=@id AND IsSystem=0"
                : "INSERT dbo.AdministrationRole (RoleId, RoleName, IsSystem, IsActive) VALUES (@id,@name,0,@active)", db, tx);
            cmd.Parameters.Add("@id", System.Data.SqlDbType.UniqueIdentifier).Value = id;
            cmd.Parameters.Add("@name", System.Data.SqlDbType.NVarChar, 64).Value = name;
            cmd.Parameters.Add("@active", System.Data.SqlDbType.Bit).Value = request.IsActive;
            if (await cmd.ExecuteNonQueryAsync(http.RequestAborted) != 1)
                return Results.Conflict(new { error = "Role missing or protected system role." });
            await AuditAsync(db, tx, http, roleId.HasValue ? "UpdateRole" : "CreateRole", id, null, name + (request.IsActive ? " | active" : " | inactive"));
            await tx.CommitAsync(http.RequestAborted);
            return Results.Ok(new RoleSummary(id, name, false, request.IsActive));
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        { return Results.Conflict(new { error = "Role name already exists." }); }
        catch (SqlException) { return Results.Problem(statusCode: 503); }
    }

    private static async Task AuditAsync(SqlConnection db, SqlTransaction tx, HttpContext http, string action, Guid roleId, Guid? userId, string details)
    {
        var actor = http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(actor, out var actorId))
            throw new InvalidOperationException("Authenticated administrator identity required.");
        await using var audit = new SqlCommand("""
            INSERT dbo.AdministrationAudit (ActorUserId,ActionCode,RoleId,TargetUserId,Details)
            VALUES (@actor,@action,@role,@user,@details)
            """, db, tx);
        audit.Parameters.Add("@actor", System.Data.SqlDbType.UniqueIdentifier).Value = actorId;
        audit.Parameters.Add("@action", System.Data.SqlDbType.NVarChar, 32).Value = action;
        audit.Parameters.Add("@role", System.Data.SqlDbType.UniqueIdentifier).Value = roleId;
        audit.Parameters.Add("@user", System.Data.SqlDbType.UniqueIdentifier).Value = (object?)userId ?? DBNull.Value;
        audit.Parameters.Add("@details", System.Data.SqlDbType.NVarChar, 512).Value = details;
        await audit.ExecuteNonQueryAsync(http.RequestAborted);
    }

    internal sealed record RoleSummary(Guid RoleId, string RoleName, bool IsSystem, bool IsActive);
}
