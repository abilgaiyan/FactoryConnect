namespace FactoryConnect.Persistence.SqlServer;

public sealed record OrganizationBootstrapNode(Guid Id, Guid? ParentId, string Code, string DisplayName, bool IsActive);
public sealed record OrganizationBootstrapInput(OrganizationBootstrapNode[] Companies,
    OrganizationBootstrapNode[] Sites, OrganizationBootstrapNode[] Departments,
    OrganizationBootstrapNode[] ProductionLines, OrganizationBootstrapNode[] Machines);

public static class OrganizationBootstrapValidation
{
    public static void Validate(OrganizationBootstrapInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var companies = ValidateLevel(input.Companies, null);
        var sites = ValidateLevel(input.Sites, companies);
        var departments = ValidateLevel(input.Departments, sites);
        var lines = ValidateLevel(input.ProductionLines, departments);
        ValidateLevel(input.Machines, lines);
    }

    private static HashSet<Guid> ValidateLevel(OrganizationBootstrapNode[] nodes, HashSet<Guid>? parents)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var identities = new HashSet<Guid>();
        var codes = new Dictionary<Guid, HashSet<string>>();
        foreach (var node in nodes)
        {
            if (node is null || node.Id == Guid.Empty || !identities.Add(node.Id) ||
                string.IsNullOrWhiteSpace(node.Code) || node.Code.Length > 64 ||
                string.IsNullOrWhiteSpace(node.DisplayName) || node.DisplayName.Length > 200 ||
                node.Code != node.Code.Trim() || node.DisplayName != node.DisplayName.Trim())
                throw new ArgumentException("Invalid or duplicate organization master identity or name.");
            if (parents is null ? node.ParentId is not null :
                node.ParentId is not { } parent || !parents.Contains(parent))
                throw new ArgumentException("Organization parent must be explicitly present in the bootstrap hierarchy.");
            var scope = node.ParentId ?? Guid.Empty;
            if (!codes.TryGetValue(scope, out var scopedCodes))
            {
                scopedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                codes.Add(scope, scopedCodes);
            }
            if (!scopedCodes.Add(node.Code))
                throw new ArgumentException("Duplicate organization code within parent scope.");
        }
        return identities;
    }
}
