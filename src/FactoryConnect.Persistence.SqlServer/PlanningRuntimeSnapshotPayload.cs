using System.Text.Json;
using System.Text.Json.Serialization;

namespace FactoryConnect.Persistence.SqlServer;

// A single payload retains both assignment collections and explicit organization mappings.
// Domain identifiers are not normalized or replaced with organization GUIDs.
public sealed record PlanningRuntimeLineIdentity(Guid OrganizationLineId, string DomainLineId);

public sealed record PlanningRuntimeSnapshotPayload(
    int Version, Guid OrganizationSiteId, Guid OrganizationCompanyId,
    string DomainSiteId, string DomainCompanyId,
    PlanningRuntimeLineIdentity[] Lines, PlanningRuntimeSnapshot Snapshot)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public string Serialize()
    {
        Validate();
        return JsonSerializer.Serialize(this, Options);
    }

    public static PlanningRuntimeSnapshotPayload Deserialize(string payload)
    {
        var result = JsonSerializer.Deserialize<PlanningRuntimeSnapshotPayload>(payload, Options)
            ?? throw new ArgumentException("Runtime snapshot payload is required.", nameof(payload));
        result.Validate();
        return result;
    }

    public void Validate()
    {
        if (Version != 1 || OrganizationSiteId == Guid.Empty || OrganizationCompanyId == Guid.Empty ||
            string.IsNullOrWhiteSpace(DomainSiteId) || string.IsNullOrWhiteSpace(DomainCompanyId))
            throw new ArgumentException("Supported version and explicit organization identities are required.");
        ArgumentNullException.ThrowIfNull(Lines);
        ArgumentNullException.ThrowIfNull(Snapshot);
        var domainLines = new HashSet<string>(StringComparer.Ordinal);
        var organizationLines = new HashSet<Guid>();
        foreach (var line in Lines)
        {
            if (line.OrganizationLineId == Guid.Empty || string.IsNullOrWhiteSpace(line.DomainLineId) ||
                !domainLines.Add(line.DomainLineId) || !organizationLines.Add(line.OrganizationLineId))
                throw new ArgumentException("Line identity mappings must be nonempty and one-to-one.");
        }

        Snapshot.Validate();
        foreach (var shift in Snapshot.Shifts)
            ValidateScope(shift.CompanyId, shift.SiteId, shift.ProductionLineId);
        foreach (var planned in Snapshot.Planned)
            ValidateScope(planned.CompanyId, planned.SiteId, planned.ProductionLineId);

        void ValidateScope(string company, string site, string? line)
        {
            if (!string.Equals(company, DomainCompanyId, StringComparison.Ordinal) ||
                !string.Equals(site, DomainSiteId, StringComparison.Ordinal) ||
                (line is not null && !domainLines.Contains(line)))
                throw new ArgumentException("Assignment scope is not covered by the explicit organization mapping.");
        }
    }
}
