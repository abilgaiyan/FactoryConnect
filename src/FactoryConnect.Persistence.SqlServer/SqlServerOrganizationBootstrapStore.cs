using System.Data;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Callers must authorize the administrator and verify the commissioned source before import.
public sealed class SqlServerOrganizationBootstrapStore(string connectionString)
{
    public async Task<int> ImportAsync(OrganizationBootstrapInput input, Guid actorId,
        CancellationToken cancellationToken)
    {
        OrganizationBootstrapValidation.Validate(input);
        if (actorId == Guid.Empty)
            throw new ArgumentException("Administrator identity is required.", nameof(actorId));
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using (var actor = new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.LocalUser WHERE UserId=@actor AND IsActive=1;
            """, connection, transaction))
        {
            actor.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
            if ((long)(await actor.ExecuteScalarAsync(cancellationToken) ?? 0L) != 1)
                throw new ArgumentException("Active actor is required.", nameof(actorId));
        }
        var inserted = 0;
        inserted += await ImportLevelAsync(connection, transaction, input.Companies, actorId, "Company",
            """
            SELECT CAST(NULL AS uniqueidentifier), Code, DisplayName, IsActive
            FROM dbo.OrganizationCompany WITH (UPDLOCK,HOLDLOCK) WHERE CompanyId=@id;
            """,
            """
            INSERT dbo.OrganizationCompany (CompanyId,Code,DisplayName,IsActive)
            VALUES (@id,@code,@name,@active);
            """, cancellationToken);
        inserted += await ImportLevelAsync(connection, transaction, input.Sites, actorId, "Site",
            """
            SELECT CompanyId, Code, DisplayName, IsActive
            FROM dbo.OrganizationSite WITH (UPDLOCK,HOLDLOCK) WHERE SiteId=@id;
            """,
            """
            INSERT dbo.OrganizationSite (SiteId,CompanyId,Code,DisplayName,IsActive)
            VALUES (@id,@parent,@code,@name,@active);
            """, cancellationToken);
        inserted += await ImportLevelAsync(connection, transaction, input.Departments, actorId, "Department",
            """
            SELECT SiteId, Code, DisplayName, IsActive
            FROM dbo.OrganizationDepartment WITH (UPDLOCK,HOLDLOCK) WHERE DepartmentId=@id;
            """,
            """
            INSERT dbo.OrganizationDepartment (DepartmentId,SiteId,Code,DisplayName,IsActive)
            VALUES (@id,@parent,@code,@name,@active);
            """, cancellationToken);
        inserted += await ImportLevelAsync(connection, transaction, input.ProductionLines, actorId, "ProductionLine",
            """
            SELECT DepartmentId, Code, DisplayName, IsActive
            FROM dbo.OrganizationProductionLine WITH (UPDLOCK,HOLDLOCK) WHERE ProductionLineId=@id;
            """,
            """
            INSERT dbo.OrganizationProductionLine (ProductionLineId,DepartmentId,Code,DisplayName,IsActive)
            VALUES (@id,@parent,@code,@name,@active);
            """, cancellationToken);
        inserted += await ImportLevelAsync(connection, transaction, input.Machines, actorId, "Machine",
            """
            SELECT ProductionLineId, Code, DisplayName, IsActive
            FROM dbo.OrganizationMachine WITH (UPDLOCK,HOLDLOCK) WHERE MachineId=@id;
            """,
            """
            INSERT dbo.OrganizationMachine (MachineId,ProductionLineId,Code,DisplayName,IsActive)
            VALUES (@id,@parent,@code,@name,@active);
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return inserted;
    }

    private static async Task<int> ImportLevelAsync(SqlConnection connection, SqlTransaction transaction,
        OrganizationBootstrapNode[] nodes, Guid actorId, string entityType, string selectSql,
        string insertSql, CancellationToken cancellationToken)
    {
        var inserted = 0;
        foreach (var node in nodes.OrderBy(node => node.Id))
        {
            await using (var select = new SqlCommand(selectSql, connection, transaction))
            {
                select.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = node.Id;
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    Guid? parent = reader.IsDBNull(0) ? null : reader.GetGuid(0);
                    if (parent != node.ParentId || reader.GetString(1) != node.Code ||
                        reader.GetString(2) != node.DisplayName || reader.GetBoolean(3) != node.IsActive)
                        throw new InvalidOperationException("Existing organization master conflicts with bootstrap input.");
                    continue;
                }
            }
            await using (var insert = new SqlCommand(insertSql, connection, transaction))
            {
                AddNodeParameters(insert, node);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }
            await using var audit = new SqlCommand("""
                INSERT dbo.OrganizationAudit (ActorUserId,EntityType,EntityId,ActionCode,ParentId,Code,DisplayName,IsActive)
                VALUES (@actor,@type,@id,N'Create',@parent,@code,@name,@active);
                """, connection, transaction);
            AddNodeParameters(audit, node);
            audit.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actorId;
            audit.Parameters.Add("@type", SqlDbType.NVarChar, 32).Value = entityType;
            await audit.ExecuteNonQueryAsync(cancellationToken);
            inserted++;
        }
        return inserted;
    }

    private static void AddNodeParameters(SqlCommand command, OrganizationBootstrapNode node)
    {
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = node.Id;
        command.Parameters.Add("@parent", SqlDbType.UniqueIdentifier).Value = (object?)node.ParentId ?? DBNull.Value;
        command.Parameters.Add("@code", SqlDbType.NVarChar, 64).Value = node.Code;
        command.Parameters.Add("@name", SqlDbType.NVarChar, 200).Value = node.DisplayName;
        command.Parameters.Add("@active", SqlDbType.Bit).Value = node.IsActive;
    }
}
