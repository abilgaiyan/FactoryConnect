using FactoryConnect.Abstractions;
using FactoryConnect.Edge;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class SupervisorPublicationContextTests
{
    [Theory]
    [InlineData(null, null, null, true)]
    [InlineData("order", "part", "operation", true)]
    [InlineData("order", null, "operation", true)]
    [InlineData("other", null, null, false)]
    [InlineData(null, "other", null, false)]
    [InlineData(null, null, "other", false)]
    public void ApprovedPublicationFillsOnlyUnassignedContext(
        string? order, string? part, string? operation, bool accepted)
    {
        var machine = new MachineId(Guid.NewGuid());
        var start = new DateTimeOffset(2026, 10, 28, 2, 0, 0, TimeSpan.Zero);
        var scope = new ProductionContextProcessingScope
        {
            CompanyId = new CompanyId("company"),
            SiteId = new SiteId("site"),
            ProductionLineId = new ProductionLineId("line"),
            MachineId = machine,
            StreamId = new ObservationStreamId(machine, "activity"),
        };
        var context = new ProductionContextAssignment
        {
            Id = new ProductionContextAssignmentId("context"),
            CompanyId = scope.CompanyId,
            SiteId = scope.SiteId,
            ProductionLineId = scope.ProductionLineId,
            MachineId = machine,
            EffectiveFrom = start,
            ProductionOrderId = order is null ? null : new ProductionOrderId(order),
            PartId = part is null ? null : new PartId(part),
            OperationId = operation is null ? null : new OperationId(operation),
        };
        var publication = new SqlServerSupervisorPublicationSourceReader.Publication(
            new ObservationPosition(1), Guid.NewGuid(), "assignment", "shift",
            start, start.AddHours(8), "order", "part", "operation", 118, 2, 50);
        if (!accepted)
        {
            Assert.Throws<InvalidDataException>(() =>
                SupervisorPublicationQuantityEvidenceReader.CreateEvidence(publication, scope, context));
            return;
        }

        var evidence = SupervisorPublicationQuantityEvidenceReader.CreateEvidence(publication, scope, context);
        Assert.Equal(new ProductionOrderId("order"), evidence.ProductionOrderId);
        Assert.Equal(new PartId("part"), evidence.PartId);
        Assert.Equal(new OperationId("operation"), evidence.OperationId);
        Assert.Equal(context.Id, evidence.ProductionContextAssignmentId);
        Assert.Equal(120, evidence.PartCountIncrement);
        Assert.Equal(118, evidence.GoodQuantity);
        Assert.Equal(2, evidence.RejectedQuantity);
        Assert.Equal(publication.EndsAtUtc.AddTicks(-1), evidence.OccurredAtUtc);
    }
}
