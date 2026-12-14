using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed class SqlServerMachineSignalMasterStore(string connectionString)
{
    public async Task<MachineSignalMasterPayload?> ReadAsync(Guid machineId, string streamKey, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            SELECT SignalMasterPayload FROM dbo.OrganizationMachine WHERE MachineId=@machine;
            """, connection);
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string payload ? MachineSignalMasterPayload.Deserialize(payload, machineId, streamKey) : null;
    }

    public async Task<MachineSignalMasterPayload> ReadRuntimeAsync(Guid machineId, string streamKey, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            SELECT m.SignalMasterPayload, m.AcquisitionMasterPayload
            FROM dbo.OrganizationMachine m
            JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId=m.ProductionLineId
            JOIN dbo.OrganizationDepartment d ON d.DepartmentId=l.DepartmentId
            JOIN dbo.OrganizationSite s ON s.SiteId=d.SiteId
            JOIN dbo.OrganizationCompany c ON c.CompanyId=s.CompanyId
            WHERE m.MachineId=@machine AND m.IsActive=1 AND l.IsActive=1 AND d.IsActive=1
                AND s.IsActive=1 AND c.IsActive=1
                AND m.SignalCommissionedByUserId IS NOT NULL AND m.SignalCommissionedAtUtc IS NOT NULL
                AND m.AcquisitionCommissionedByUserId IS NOT NULL AND m.AcquisitionCommissionedAtUtc IS NOT NULL;
            """, connection);
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(0) || reader.IsDBNull(1))
            throw new InvalidOperationException($"Machine {machineId} has incomplete runtime commissioning.");
        var acquisition = AcquisitionMasterPayload.Deserialize(reader.GetString(1), machineId);
        if (!string.Equals(streamKey, $"mtconnect:{acquisition.DeviceKey.Trim().ToUpperInvariant()}", StringComparison.Ordinal))
            throw new InvalidOperationException("Runtime stream differs from commissioned acquisition identity.");
        return MachineSignalMasterPayload.Deserialize(reader.GetString(0), machineId, streamKey);
    }

    // Initial commissioning only; mapping changes require a separate continuity workflow.
    public async Task<bool> ImportInitialAsync(MachineSignalMasterPayload master, Guid actorId, CancellationToken cancellationToken)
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
            SELECT m.AcquisitionMasterPayload, m.SignalMasterPayload,
                m.SignalCommissionedByUserId, m.SignalCommissionedAtUtc
            FROM dbo.OrganizationMachine m WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.OrganizationProductionLine l WITH (HOLDLOCK) ON l.ProductionLineId=m.ProductionLineId
            JOIN dbo.OrganizationDepartment d WITH (HOLDLOCK) ON d.DepartmentId=l.DepartmentId
            JOIN dbo.OrganizationSite s WITH (HOLDLOCK) ON s.SiteId=d.SiteId
            JOIN dbo.OrganizationCompany c WITH (HOLDLOCK) ON c.CompanyId=s.CompanyId
            WHERE m.MachineId=@machine AND l.IsActive=1 AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1
                AND m.AcquisitionCommissionedByUserId IS NOT NULL AND m.AcquisitionCommissionedAtUtc IS NOT NULL;
            """, connection, transaction);
        read.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = master.MachineId;
        bool alreadyCommissioned;
        await using (var reader = await read.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(0))
                throw new InvalidOperationException("A commissioned acquisition master and active parent hierarchy are required.");
            var acquisition = AcquisitionMasterPayload.Deserialize(reader.GetString(0), master.MachineId);
            // Match MtConnectObservationStreamId.Create without introducing an Edge dependency.
            var expectedStream = $"mtconnect:{acquisition.DeviceKey.Trim().ToUpperInvariant()}";
            if (!string.Equals(master.StreamKey, expectedStream, StringComparison.Ordinal))
                throw new InvalidOperationException("Signal master must belong to the commissioned acquisition stream.");
            alreadyCommissioned = !reader.IsDBNull(1);
            if (alreadyCommissioned)
            {
                if (reader.IsDBNull(2) || reader.IsDBNull(3))
                    throw new InvalidOperationException("Existing signal commissioning receipt is incomplete.");
                var previous = MachineSignalMasterPayload.Deserialize(reader.GetString(1), master.MachineId, expectedStream);
                if (!string.Equals(previous.Serialize(), payload, StringComparison.Ordinal))
                    throw new InvalidOperationException("Existing signal commissioning cannot be overwritten by import.");
            }
            else if (!reader.IsDBNull(2) || !reader.IsDBNull(3))
                throw new InvalidOperationException("Unexpected signal commissioning receipt.");
        }

        if (alreadyCommissioned)
        {
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        await using var update = new SqlCommand("""
            UPDATE dbo.OrganizationMachine SET SignalMasterPayload=@payload,
                SignalCommissionedByUserId=@actor, SignalCommissionedAtUtc=SYSUTCDATETIME()
            WHERE MachineId=@machine AND SignalMasterPayload IS NULL;
            """, connection, transaction);
        update.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = master.MachineId;
        update.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        update.Parameters.Add("@payload", SqlDbType.NVarChar, -1).Value = payload;
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Signal commissioning was not persisted.");
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
