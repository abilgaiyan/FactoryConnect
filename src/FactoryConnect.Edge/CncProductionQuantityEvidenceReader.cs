using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FactoryConnect.Abstractions;
using FactoryConnect.Core;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Edge;

// Explicitly constructed only for a commissioned CNC stream. Runtime registration
// is separate from reader acceptance.
public sealed class CncProductionQuantityEvidenceReader(
    CncQuantityCounterBinding binding,
    ObservationStreamId quantityStream,
    ProductionContextProcessingScope scope,
    IDurableObservationReader observations,
    SqlServerCncBaselineReader baselines,
    SqlServerCncContinuityQualifier continuity,
    IProductionContextReader contexts,
    ShiftOccurrenceResolver shifts) : IProgressiveProductionQuantityEvidenceReader
{
    public async Task<IReadOnlyList<DurableProductionQuantityEvidence>> ReadAsync(
        ObservationStreamId streamId, ObservationPosition? afterPosition, int batchSize,
        CancellationToken cancellationToken) =>
        (await ReadProgressAsync(streamId, afterPosition, batchSize, cancellationToken)).Evidence;

    public async Task<ProductionQuantityReadProgress> ReadProgressAsync(
        ObservationStreamId streamId, ObservationPosition? afterPosition, int batchSize,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        scope.Validate();
        if (streamId != quantityStream || streamId.MachineId != scope.MachineId ||
            scope.MachineId.Value != binding.MachineId ||
            !string.Equals(scope.StreamId.StreamKey, binding.AcquisitionStreamKey, StringComparison.Ordinal))
            throw new InvalidOperationException("CNC quantity stream differs from commissioned scope.");

        var baseline = await baselines.ReadAsync(binding, scope.StreamId, afterPosition, cancellationToken);
        var page = await observations.ReadAsync(new ObservationReadRequest(scope.StreamId, afterPosition, batchSize), cancellationToken);
        var evaluated = await CncQualifiedCounterPage.EvaluateAsync(binding, afterPosition, baseline,
            page.Observations, batchSize, (a, b, token) => continuity.VerifyAsync(a, b, 128, token), cancellationToken);
        var evidence = new List<DurableProductionQuantityEvidence>();
        var previous = baseline;
        foreach (var candidate in evaluated.Candidates)
        {
            var item = page.Observations.Single(row => row.Position == candidate.Position);
            if (candidate.Delta.Disposition == CncCounterDeltaDisposition.Increment)
            {
                if (previous is null) throw new InvalidDataException("Increment has no baseline.");
                var timestamp = item.Observation.Timestamp;
                var start = previous.Observation.Timestamp;
                var date = DateOnly.FromDateTime(timestamp.UtcDateTime);
                var occurrences = await shifts.ResolveAsync(scope.SiteId, scope.ProductionLineId,
                    date.AddDays(-1), date.AddDays(2), cancellationToken);
                var matches = occurrences.Where(x => start >= x.StartsAtUtc && timestamp < x.EndsAtUtc).ToArray();
                var assignments = await contexts.ReadAsync(scope.MachineId, start, timestamp.AddTicks(1), cancellationToken);
                var current = assignments.Where(x => x.Contains(start) && x.Contains(timestamp)).ToArray();
                if (matches.Length != 1 || current.Length != 1 ||
                    (scope.ProductionStartsAt is { } productionStart && start < productionStart))
                    throw new InvalidOperationException("CNC increment crosses an unresolved production boundary.");
                var context = current[0];
                var identity = string.Create(CultureInfo.InvariantCulture,
                    $"cnc/v1:{binding.MachineId:D}:{binding.AcquisitionStreamKey}:{item.InstanceId}:{item.Sequence}:{item.Position.Value}");
                var fact = new ProductionQuantityEvidence
                {
                    Id = new ProductionQuantityEvidenceId("cnc:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))),
                    MachineId = scope.MachineId, CompanyId = scope.CompanyId, SiteId = scope.SiteId,
                    ProductionLineId = scope.ProductionLineId, ShiftId = matches[0].ShiftId,
                    ProductionContextAssignmentId = context.Id, ProductionOrderId = context.ProductionOrderId,
                    OperationId = context.OperationId, PartId = context.PartId, OperatorId = context.OperatorId,
                    OccurredAtUtc = timestamp, PartCountIncrement = checked((int)candidate.Delta.CandidateIncrement)
                };
                fact.Validate();
                evidence.Add(new(item.Position, streamId, fact));
            }
            previous = item;
        }
        return new(streamId, evaluated.AcceptedThrough, evaluated.ProcessedCount, evidence.AsReadOnly());
    }
}
