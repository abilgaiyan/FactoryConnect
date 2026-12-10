using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed class SqlServerAcquisitionMasterStore(string connectionString)
{
    public async Task<AcquisitionMasterPayload?> ReadAsync(Guid machineId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            SELECT AcquisitionMasterPayload FROM dbo.OrganizationMachine
            WHERE MachineId=@machine;
            """, connection);
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string payload ? AcquisitionMasterPayload.Deserialize(payload, machineId) : null;
    }

    // A site-scoped runtime snapshot; never silently omit an active uncommissioned machine.
    public async Task<IReadOnlyList<AcquisitionMasterPayload>> ListRuntimeAsync(Guid siteId, CancellationToken cancellationToken)
    {
        if (siteId == Guid.Empty) throw new ArgumentException("A site identity is required.", nameof(siteId));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            SELECT m.MachineId, m.AcquisitionMasterPayload,
                m.AcquisitionCommissionedByUserId, m.AcquisitionCommissionedAtUtc
            FROM dbo.OrganizationMachine m
            JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId=m.ProductionLineId
            JOIN dbo.OrganizationDepartment d ON d.DepartmentId=l.DepartmentId
            JOIN dbo.OrganizationSite s ON s.SiteId=d.SiteId
            JOIN dbo.OrganizationCompany c ON c.CompanyId=s.CompanyId
            WHERE s.SiteId=@site AND m.IsActive=1 AND l.IsActive=1
                AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1
            ORDER BY m.MachineId;
            """, connection);
        command.Parameters.Add("@site", SqlDbType.UniqueIdentifier).Value = siteId;
        var masters = new List<AcquisitionMasterPayload>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var machineId = reader.GetGuid(0);
            if (reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3))
                throw new InvalidOperationException($"Active machine {machineId} has no complete commissioning receipt.");
            masters.Add(AcquisitionMasterPayload.Deserialize(reader.GetString(1), machineId));
        }
        if (masters.Count == 0)
            throw new InvalidOperationException("No active commissioned machines exist for the selected site.");
        return masters.AsReadOnly();
    }

    // Initial commissioning only. Changing an existing endpoint or device requires
    // a separate qualified workflow. No acquisition cursor table is written here.
    public async Task<bool> ImportInitialAsync(AcquisitionMasterPayload master, Guid actorId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(master);
        var payload = master.Serialize();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var actor = new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.LocalUser WITH (HOLDLOCK)
            WHERE UserId=@actor AND IsActive=1;
            """, connection, transaction);
        actor.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        if (await actor.ExecuteScalarAsync(cancellationToken) is not long count || count != 1)
            throw new InvalidOperationException("An active commissioning actor is required.");
        await using var read = new SqlCommand("""
            SELECT m.AcquisitionMasterPayload
            FROM dbo.OrganizationMachine m WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.OrganizationProductionLine l WITH (HOLDLOCK) ON l.ProductionLineId=m.ProductionLineId
            JOIN dbo.OrganizationDepartment d WITH (HOLDLOCK) ON d.DepartmentId=l.DepartmentId
            JOIN dbo.OrganizationSite s WITH (HOLDLOCK) ON s.SiteId=d.SiteId
            JOIN dbo.OrganizationCompany c WITH (HOLDLOCK) ON c.CompanyId=s.CompanyId
            WHERE m.MachineId=@machine AND m.IsActive=1 AND l.IsActive=1
                AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1;
            """, connection, transaction);
        read.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = master.MachineId;
        var existing = await read.ExecuteScalarAsync(cancellationToken);
        if (existing is null)
            throw new InvalidOperationException("An active machine and active organization hierarchy are required.");
        if (existing is string previous)
        {
            if (AcquisitionMasterPayload.Deserialize(previous, master.MachineId) != master)
                throw new InvalidOperationException("Existing acquisition commissioning cannot be overwritten by import.");
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        await using var update = new SqlCommand("""
            UPDATE dbo.OrganizationMachine SET AcquisitionMasterPayload=@payload,
                AcquisitionCommissionedByUserId=@actor, AcquisitionCommissionedAtUtc=SYSUTCDATETIME()
            WHERE MachineId=@machine AND AcquisitionMasterPayload IS NULL AND IsActive=1;
            """, connection, transaction);
        update.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = master.MachineId;
        update.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        update.Parameters.Add("@payload", SqlDbType.NVarChar, -1).Value = payload;
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Acquisition commissioning was not persisted.");
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
