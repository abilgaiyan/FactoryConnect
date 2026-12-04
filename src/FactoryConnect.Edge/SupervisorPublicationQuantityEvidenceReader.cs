using FactoryConnect.Abstractions;
using FactoryConnect.Core;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Edge;

public sealed class SupervisorPublicationQuantityEvidenceReader(
    SqlServerSupervisorPublicationSourceReader source,
    IProductionContextReader contexts,
    ShiftOccurrenceResolver shifts,
    IReadOnlyDictionary<MachineId, ProductionContextProcessingScope> scopes)
    : IProductionQuantityEvidenceReader
{
    public const string StreamKey = "supervisor-production-quantity";

    public async Task<IReadOnlyList<DurableProductionQuantityEvidence>> ReadAsync(
        ObservationStreamId streamId, ObservationPosition? afterPosition,
        int batchSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(streamId);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        if (streamId.StreamKey != StreamKey || !scopes.TryGetValue(streamId.MachineId, out var scope))
            throw new InvalidOperationException("Supervisor quantity stream is not configured.");

        var publications = await source.ReadAsync(scope.MachineId, afterPosition,
            Math.Min(batchSize, 1000), cancellationToken);
        var result = new List<DurableProductionQuantityEvidence>(publications.Count);
        foreach (var publication in publications)
        {
            var start = publication.StartsAtUtc;
            var end = publication.EndsAtUtc;
            if (end <= start || (scope.ProductionStartsAt is { } bound && start < bound))
                throw new InvalidDataException("Supervisor publication is outside the admitted production scope.");
            var date = DateOnly.FromDateTime(start.UtcDateTime);
            var occurrences = await shifts.ResolveAsync(scope.SiteId, scope.ProductionLineId,
                date.AddDays(-1), date.AddDays(2), cancellationToken);
            var matches = occurrences.Where(occurrence =>
                occurrence.StartsAtUtc == start && occurrence.EndsAtUtc == end &&
                occurrence.SourceAssignmentId.Value == publication.AssignmentId &&
                occurrence.ShiftId.Value == publication.ShiftId &&
                occurrence.CompanyId == scope.CompanyId).ToArray();
            var assignments = await contexts.ReadAsync(scope.MachineId, start, end, cancellationToken);
            var intersecting = assignments.Where(assignment => assignment.Intersects(start, end)).ToArray();
            if (matches.Length != 1 || intersecting.Length != 1)
                throw new InvalidDataException("Supervisor publication requires one exact shift and production context.");
            var context = intersecting[0];
            var evidence = CreateEvidence(publication, scope, context);
            result.Add(new DurableProductionQuantityEvidence(publication.Position, streamId, evidence));
        }
        return result;
    }
    public static ProductionQuantityEvidence CreateEvidence(
        SqlServerSupervisorPublicationSourceReader.Publication publication,
        ProductionContextProcessingScope scope, ProductionContextAssignment context)
    {
        var start = publication.StartsAtUtc;
        var end = publication.EndsAtUtc;
        if (end <= start || (scope.ProductionStartsAt is { } bound && start < bound))
            throw new InvalidDataException("Supervisor publication is outside the admitted production scope.");
    if (!context.Contains(start) || !context.Contains(end.AddTicks(-1)) ||
        context.CompanyId != scope.CompanyId || context.SiteId != scope.SiteId ||
        context.ProductionLineId != scope.ProductionLineId || context.MachineId != scope.MachineId ||
        (context.ProductionOrderId is { } order && order.Value != publication.ProductionOrder) ||
        (context.PartId is { } part && part.Value != publication.PartNumber) ||
        (context.OperationId is { } operation && operation.Value != publication.Operation))
        throw new InvalidDataException("Supervisor publication conflicts with the configured production context.");

    var evidence = new ProductionQuantityEvidence
    {
        Id = new ProductionQuantityEvidenceId($"supervisor-publication:{publication.PublicationId:D}"),
        CompanyId = scope.CompanyId,
        SiteId = scope.SiteId,
        ProductionLineId = scope.ProductionLineId,
        MachineId = scope.MachineId,
        ShiftId = new ShiftId(publication.ShiftId),
        ProductionContextAssignmentId = context.Id,
        ProductionOrderId = new ProductionOrderId(publication.ProductionOrder),
        PartId = new PartId(publication.PartNumber),
        OperationId = new OperationId(publication.Operation),
        OperatorId = context.OperatorId,
        OccurredAtUtc = end.AddTicks(-1),
        PartCountIncrement = checked(publication.GoodQuantity + publication.RejectedQuantity),
        GoodQuantity = publication.GoodQuantity,
        RejectedQuantity = publication.RejectedQuantity,
    };
    evidence.Validate();
        return evidence;
    }
}
