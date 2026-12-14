using System.Text.Json;
using System.Text.Json.Serialization;
using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record RuntimeProductionContext(string AssignmentId, DateTimeOffset EffectiveFrom,
    DateTimeOffset? EffectiveTo, string? ProductionOrderId = null, string? OperationId = null,
    string? PartId = null, string? OperatorId = null);

public sealed record ProductionContextMasterPayload(int Version, Guid MachineId, Guid OrganizationCompanyId,
    Guid OrganizationSiteId, Guid OrganizationLineId, string CompanyId, string SiteId, string LineId,
    string ActivityStreamKey, DateTimeOffset? ProductionStartsAt, RuntimeProductionContext[] Contexts)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public ProductionContextAssignment[] ToAssignments() => Contexts.Select(context => new ProductionContextAssignment
    {
        Id = new(context.AssignmentId), MachineId = new(MachineId), CompanyId = new(CompanyId),
        SiteId = new(SiteId), ProductionLineId = new(LineId),
        EffectiveFrom = context.EffectiveFrom, EffectiveTo = context.EffectiveTo,
        ProductionOrderId = context.ProductionOrderId is null ? null : new ProductionOrderId(context.ProductionOrderId),
        OperationId = context.OperationId is null ? null : new OperationId(context.OperationId),
        PartId = context.PartId is null ? null : new PartId(context.PartId),
        OperatorId = context.OperatorId is null ? null : new OperatorId(context.OperatorId)
    }).ToArray();

    public void Validate()
    {
        if (Version != 1 || MachineId == Guid.Empty || OrganizationCompanyId == Guid.Empty ||
            OrganizationSiteId == Guid.Empty || OrganizationLineId == Guid.Empty ||
            string.IsNullOrWhiteSpace(CompanyId) || string.IsNullOrWhiteSpace(SiteId) ||
            string.IsNullOrWhiteSpace(LineId) || string.IsNullOrWhiteSpace(ActivityStreamKey) ||
            Contexts is null || Contexts.Length == 0)
            throw new ArgumentException("Explicit production context ownership and assignments are required.");
        var assignments = ToAssignments().OrderBy(item => item.EffectiveFrom).ToArray();
        var ids = new HashSet<ProductionContextAssignmentId>();
        for (var index = 0; index < assignments.Length; index++)
        {
            var item = assignments[index];
            item.Validate();
            if (!ids.Add(item.Id) || (index > 0 &&
                (assignments[index - 1].EffectiveTo is not { } end || end > item.EffectiveFrom)))
                throw new ArgumentException("Production context assignments must have unique identities and nonoverlapping intervals.");
        }
    }

    public string Serialize()
    {
        Validate();
        return JsonSerializer.Serialize(this, Options);
    }

    public static ProductionContextMasterPayload Deserialize(string json)
    {
        var payload = JsonSerializer.Deserialize<ProductionContextMasterPayload>(json, Options)
            ?? throw new ArgumentException("Production context master is required.");
        payload.Validate();
        return payload;
    }
}
