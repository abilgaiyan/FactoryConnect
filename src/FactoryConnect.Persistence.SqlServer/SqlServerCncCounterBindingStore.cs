using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed class SqlServerCncCounterBindingStore(string connectionString)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public Task<CncQuantityCounterBinding?> ReadAsync(Guid machineId, CancellationToken cancellationToken) =>
        ReadCoreAsync(machineId, false, cancellationToken);

    public async Task<CncQuantityCounterBinding> ReadRuntimeAsync(Guid machineId, CancellationToken cancellationToken) =>
        await ReadCoreAsync(machineId, true, cancellationToken)
            ?? throw new InvalidOperationException("A commissioned CNC counter binding is required.");

    private async Task<CncQuantityCounterBinding?> ReadCoreAsync(Guid machineId, bool runtime,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = new SqlCommand("""
            SELECT m.AcquisitionMasterPayload, m.AcquisitionCommissionedByUserId, m.AcquisitionCommissionedAtUtc,
                m.SignalMasterPayload, m.SignalCommissionedByUserId, m.SignalCommissionedAtUtc,
                m.QuantityMasterPayload, m.QuantityCommissionedByUserId, m.QuantityCommissionedAtUtc,
                m.CncCounterBindingPayload, m.CncCounterCommissionedByUserId, m.CncCounterCommissionedAtUtc
            FROM dbo.OrganizationMachine m
            JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId=m.ProductionLineId
            JOIN dbo.OrganizationDepartment d ON d.DepartmentId=l.DepartmentId
            JOIN dbo.OrganizationSite s ON s.SiteId=d.SiteId
            JOIN dbo.OrganizationCompany c ON c.CompanyId=s.CompanyId
            WHERE m.MachineId=@machine AND (@runtime=0 OR
                (m.IsActive=1 AND l.IsActive=1 AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1));
            """, connection, transaction);
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machineId;
        command.Parameters.Add("@runtime", SqlDbType.Bit).Value = runtime;
        CncQuantityCounterBinding? binding = null;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
            {
                if (reader.IsDBNull(9))
                {
                    if (!reader.IsDBNull(10) || !reader.IsDBNull(11))
                        throw new InvalidOperationException("Unexpected CNC counter commissioning receipt.");
                }
                else
                {
                    for (var index = 0; index < 12; index++)
                        if (reader.IsDBNull(index))
                            throw new InvalidOperationException("Incomplete CNC counter or prerequisite commissioning receipt.");
                    binding = JsonSerializer.Deserialize<CncQuantityCounterBinding>(reader.GetString(9), Options)
                        ?? throw new InvalidOperationException("Missing CNC counter binding.");
                    if (binding.MachineId != machineId)
                        throw new InvalidOperationException("CNC counter binding differs from its SQL machine owner.");
                    binding.ValidateAgainst(
                        ProductionQuantityMasterPayload.Deserialize(reader.GetString(6), machineId),
                        AcquisitionMasterPayload.Deserialize(reader.GetString(0), machineId),
                        MachineSignalMasterPayload.Deserialize(reader.GetString(3), machineId, binding.AcquisitionStreamKey));
                }
            }
        }
        await transaction.CommitAsync(cancellationToken);
        return binding;
    }

    public async Task<bool> ImportInitialAsync(CncQuantityCounterBinding binding, Guid actorId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(binding);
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
            SELECT m.AcquisitionMasterPayload, m.AcquisitionCommissionedByUserId, m.AcquisitionCommissionedAtUtc,
                m.SignalMasterPayload, m.SignalCommissionedByUserId, m.SignalCommissionedAtUtc,
                m.QuantityMasterPayload, m.QuantityCommissionedByUserId, m.QuantityCommissionedAtUtc,
                m.CncCounterBindingPayload, m.CncCounterCommissionedByUserId, m.CncCounterCommissionedAtUtc
            FROM dbo.OrganizationMachine m WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.OrganizationProductionLine l WITH (HOLDLOCK) ON l.ProductionLineId=m.ProductionLineId
            JOIN dbo.OrganizationDepartment d WITH (HOLDLOCK) ON d.DepartmentId=l.DepartmentId
            JOIN dbo.OrganizationSite s WITH (HOLDLOCK) ON s.SiteId=d.SiteId
            JOIN dbo.OrganizationCompany c WITH (HOLDLOCK) ON c.CompanyId=s.CompanyId
            WHERE m.MachineId=@machine AND l.IsActive=1 AND d.IsActive=1 AND s.IsActive=1 AND c.IsActive=1;
            """, connection, transaction);
        read.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = binding.MachineId;
        CncQuantityCounterBinding? previous = null;
        await using (var reader = await read.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("A machine with an active parent hierarchy is required.");
            for (var index = 0; index < 9; index++)
                if (reader.IsDBNull(index))
                    throw new InvalidOperationException("Complete acquisition, signal and quantity commissioning is required.");
            var acquisition = AcquisitionMasterPayload.Deserialize(reader.GetString(0), binding.MachineId);
            var signals = MachineSignalMasterPayload.Deserialize(reader.GetString(3), binding.MachineId,
                binding.AcquisitionStreamKey);
            var quantity = ProductionQuantityMasterPayload.Deserialize(reader.GetString(6), binding.MachineId);
            binding.ValidateAgainst(quantity, acquisition, signals);
            if (reader.IsDBNull(9))
            {
                if (!reader.IsDBNull(10) || !reader.IsDBNull(11))
                    throw new InvalidOperationException("Unexpected CNC counter commissioning receipt.");
            }
            else
            {
                if (reader.IsDBNull(10) || reader.IsDBNull(11))
                    throw new InvalidOperationException("Incomplete CNC counter commissioning receipt.");
                previous = JsonSerializer.Deserialize<CncQuantityCounterBinding>(reader.GetString(9), Options)
                    ?? throw new InvalidOperationException("Missing CNC counter binding.");
                previous.ValidateAgainst(quantity, acquisition, signals);
            }
        }
        if (previous is not null)
        {
            if (previous != binding)
                throw new InvalidOperationException("Existing CNC counter commissioning cannot be overwritten.");
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        await using var update = new SqlCommand("""
            UPDATE dbo.OrganizationMachine SET CncCounterBindingPayload=@payload,
                CncCounterCommissionedByUserId=@actor, CncCounterCommissionedAtUtc=SYSUTCDATETIME()
            WHERE MachineId=@machine AND CncCounterBindingPayload IS NULL
                AND CncCounterCommissionedByUserId IS NULL AND CncCounterCommissionedAtUtc IS NULL;
            """, connection, transaction);
        update.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = binding.MachineId;
        update.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
        update.Parameters.Add("@payload", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(binding, Options);
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("CNC counter commissioning was not persisted.");
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
