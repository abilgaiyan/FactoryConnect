using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed class SqlServerProductionQuantityMasterStore(string connectionString)
{
    public async Task<ProductionQuantityMasterPayload?> ReadAsync(Guid machineId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            SELECT QuantityMasterPayload, QuantityCommissionedByUserId, QuantityCommissionedAtUtc
            FROM dbo.OrganizationMachine WHERE MachineId=@machine;
            """, connection);
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;
        return ReadReceipt(reader, machineId);
    }

    public async Task<ProductionQuantityMasterPayload> ReadRuntimeAsync(Guid machineId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            SELECT m.QuantityMasterPayload, m.QuantityCommissionedByUserId, m.QuantityCommissionedAtUtc
            FROM dbo.OrganizationMachine m
            JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId=m.ProductionLineId
            JOIN dbo.OrganizationDepartment d ON d.DepartmentId=l.DepartmentId
            JOIN dbo.OrganizationSite s ON s.SiteId=d.SiteId
            JOIN dbo.OrganizationCompany c ON c.CompanyId=s.CompanyId
            WHERE m.MachineId=@machine AND m.IsActive=1 AND l.IsActive=1
                AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1;
            """, connection);
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException($"Machine {machineId} is not in an active organization hierarchy.");
        return ReadReceipt(reader, machineId)
            ?? throw new InvalidOperationException($"Machine {machineId} has no commissioned quantity authority.");
    }

    // Initial commissioning only. Source transitions require separate continuity qualification.
    public async Task<bool> ImportInitialAsync(ProductionQuantityMasterPayload master, Guid actorId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(master);
        var payload = master.Serialize();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await using var actor = new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.LocalUser WITH (HOLDLOCK)
            WHERE UserId=@actor AND IsActive=1;
            """, connection, transaction);
        actor.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        if (await actor.ExecuteScalarAsync(cancellationToken) is not long count || count != 1)
            throw new InvalidOperationException("An active commissioning actor is required.");

        await using var read = new SqlCommand("""
            SELECT m.QuantityMasterPayload, m.QuantityCommissionedByUserId, m.QuantityCommissionedAtUtc
            FROM dbo.OrganizationMachine m WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.OrganizationProductionLine l WITH (HOLDLOCK) ON l.ProductionLineId=m.ProductionLineId
            JOIN dbo.OrganizationDepartment d WITH (HOLDLOCK) ON d.DepartmentId=l.DepartmentId
            JOIN dbo.OrganizationSite s WITH (HOLDLOCK) ON s.SiteId=d.SiteId
            JOIN dbo.OrganizationCompany c WITH (HOLDLOCK) ON c.CompanyId=s.CompanyId
            WHERE m.MachineId=@machine AND l.IsActive=1 AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1;
            """, connection, transaction);
        read.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = master.MachineId;
        ProductionQuantityMasterPayload? previous;
        await using (var reader = await read.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("A machine with an active parent hierarchy is required.");
            previous = ReadReceipt(reader, master.MachineId);
        }

        if (previous is not null)
        {
            if (previous != master)
                throw new InvalidOperationException("Existing quantity commissioning cannot be overwritten by import.");
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        await using var update = new SqlCommand("""
            UPDATE dbo.OrganizationMachine SET QuantityMasterPayload=@payload,
                QuantityCommissionedByUserId=@actor, QuantityCommissionedAtUtc=SYSUTCDATETIME()
            WHERE MachineId=@machine AND QuantityMasterPayload IS NULL
                AND QuantityCommissionedByUserId IS NULL AND QuantityCommissionedAtUtc IS NULL;
            """, connection, transaction);
        update.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = master.MachineId;
        update.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        update.Parameters.Add("@payload", SqlDbType.NVarChar, -1).Value = payload;
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Quantity commissioning was not persisted.");
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static ProductionQuantityMasterPayload? ReadReceipt(SqlDataReader reader, Guid machineId)
    {
        if (reader.IsDBNull(0))
        {
            if (!reader.IsDBNull(1) || !reader.IsDBNull(2))
                throw new InvalidOperationException("Unexpected quantity commissioning receipt.");
            return null;
        }
        if (reader.IsDBNull(1) || reader.IsDBNull(2))
            throw new InvalidOperationException("Existing quantity commissioning receipt is incomplete.");
        return ProductionQuantityMasterPayload.Deserialize(reader.GetString(0), machineId);
    }
}
