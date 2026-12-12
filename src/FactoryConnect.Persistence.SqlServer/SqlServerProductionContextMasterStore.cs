using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed class SqlServerProductionContextMasterStore(string connectionString)
{
    public async Task<ProductionContextMasterPayload> ReadRuntimeAsync(Guid machineId, CancellationToken cancellationToken) =>
        await ReadAsync(machineId, cancellationToken, requireActive: true)
            ?? throw new InvalidOperationException("Commissioned production context is required.");

    public async Task<ProductionContextMasterPayload?> ReadAsync(Guid machineId, CancellationToken cancellationToken, bool requireActive = false)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            SELECT m.ProductionContextPayload,m.ProductionContextCommissionedByUserId,m.ProductionContextCommissionedAtUtc,
                c.CompanyId,s.SiteId,l.ProductionLineId
            FROM dbo.OrganizationMachine m
            JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId=m.ProductionLineId
            JOIN dbo.OrganizationDepartment d ON d.DepartmentId=l.DepartmentId
            JOIN dbo.OrganizationSite s ON s.SiteId=d.SiteId
            JOIN dbo.OrganizationCompany c ON c.CompanyId=s.CompanyId
            WHERE m.MachineId=@machine AND (@active=0 OR m.IsActive=1) AND l.IsActive=1 AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1;
            """, connection);
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId;
        command.Parameters.Add("@active", SqlDbType.Bit).Value = requireActive;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        if (reader.IsDBNull(0) && reader.IsDBNull(1) && reader.IsDBNull(2)) return null;
        if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2))
            throw new InvalidOperationException("Incomplete production context commissioning receipt.");
        var payload = ProductionContextMasterPayload.Deserialize(reader.GetString(0));
        if (payload.MachineId != machineId || payload.OrganizationCompanyId != reader.GetGuid(3) ||
            payload.OrganizationSiteId != reader.GetGuid(4) || payload.OrganizationLineId != reader.GetGuid(5))
            throw new InvalidOperationException("Production context ownership differs from SQL organization.");
        return payload;
    }

    public async Task<bool> ImportInitialAsync(ProductionContextMasterPayload payload, Guid actorId, CancellationToken cancellationToken)
    {
        var json = payload.Serialize();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await using var command = new SqlCommand("""
            SELECT m.ProductionContextPayload,m.ProductionContextCommissionedByUserId,m.ProductionContextCommissionedAtUtc
            FROM dbo.OrganizationMachine m WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId=m.ProductionLineId
            JOIN dbo.OrganizationDepartment d ON d.DepartmentId=l.DepartmentId
            JOIN dbo.OrganizationSite s ON s.SiteId=d.SiteId
            JOIN dbo.OrganizationCompany c ON c.CompanyId=s.CompanyId
            WHERE m.MachineId=@machine AND l.ProductionLineId=@line AND s.SiteId=@site AND c.CompanyId=@company
                AND l.IsActive=1 AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1
                AND EXISTS (SELECT 1 FROM dbo.LocalUser WHERE UserId=@actor AND IsActive=1);
            """, connection, transaction);
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = payload.MachineId;
        command.Parameters.Add("@line", SqlDbType.UniqueIdentifier).Value = payload.OrganizationLineId;
        command.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = payload.OrganizationSiteId;
        command.Parameters.Add("@company", SqlDbType.UniqueIdentifier).Value = payload.OrganizationCompanyId;
        command.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        string? existing;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Active actor and matching organization hierarchy are required.");
            existing = reader.IsDBNull(0) ? null : reader.GetString(0);
            if (reader.IsDBNull(1) != (existing is null) || reader.IsDBNull(2) != (existing is null))
                throw new InvalidOperationException("Incomplete production context commissioning receipt.");
        }
        if (existing is not null)
        {
            if (!string.Equals(existing, json, StringComparison.Ordinal))
                throw new InvalidOperationException("Existing production context cannot be overwritten.");
            await transaction.CommitAsync(cancellationToken);
            return false;
        }
        await using var update = new SqlCommand("""
            UPDATE dbo.OrganizationMachine SET ProductionContextPayload=@json,
                ProductionContextCommissionedByUserId=@actor,ProductionContextCommissionedAtUtc=SYSUTCDATETIME()
            WHERE MachineId=@machine AND ProductionContextPayload IS NULL;
            """, connection, transaction);
        update.Parameters.Add("@json", SqlDbType.NVarChar, -1).Value = json;
        update.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        update.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = payload.MachineId;
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Production context commissioning was not persisted.");
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
