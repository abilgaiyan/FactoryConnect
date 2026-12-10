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
