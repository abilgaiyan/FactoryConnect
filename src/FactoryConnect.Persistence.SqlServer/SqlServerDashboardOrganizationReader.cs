using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record DashboardOrganizationMachine(Guid MachineId, Guid CompanyId, Guid SiteId,
    Guid DepartmentId, Guid ProductionLineId, string DisplayName, string LineName);

public sealed class SqlServerDashboardOrganizationReader(string connectionString)
{
    public async Task<IReadOnlyList<DashboardOrganizationMachine>> ReadAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.MachineId, c.CompanyId, s.SiteId, d.DepartmentId,
                   l.ProductionLineId, m.DisplayName, l.DisplayName
            FROM dbo.OrganizationMachine m
            JOIN dbo.OrganizationProductionLine l ON l.ProductionLineId = m.ProductionLineId
            JOIN dbo.OrganizationDepartment d ON d.DepartmentId = l.DepartmentId
            JOIN dbo.OrganizationSite s ON s.SiteId = d.SiteId
            JOIN dbo.OrganizationCompany c ON c.CompanyId = s.CompanyId
            WHERE m.IsActive = 1 AND l.IsActive = 1 AND d.IsActive = 1
              AND s.IsActive = 1 AND c.IsActive = 1
            ORDER BY m.MachineId;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<DashboardOrganizationMachine>();
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.GetGuid(3), reader.GetGuid(4), reader.GetString(5), reader.GetString(6)));
        return result;
    }
}
