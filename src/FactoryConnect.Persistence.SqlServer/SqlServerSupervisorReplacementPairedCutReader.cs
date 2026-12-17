using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>
/// Shadow membership only. OriginalSourceId retains population identity; a candidate
/// replaces its operands without acquiring a second production evidence ID or cursor.
/// </summary>
public sealed record SupervisorReplacementCutMember(
    ProductionQuantityEvidenceId OriginalSourceId, Guid? ReplacementCandidateId,
    ShiftOccurrenceId Occurrence, ProductionDayId ProductionDayId,
    int Good, int Rejected, decimal IdealProductionSeconds)
{
    public int Produced => checked(Good + Rejected);
}

public sealed record SupervisorReplacementCutTotals(long Good, long Rejected, decimal IdealProductionSeconds)
{
    public long Produced => checked(Good + Rejected);

    internal static SupervisorReplacementCutTotals Sum(IEnumerable<SupervisorReplacementCutMember> members)
    {
        long good = 0, rejected = 0;
        decimal idealSeconds = 0;
        foreach (var member in members)
        {
            good = checked(good + member.Good);
            rejected = checked(rejected + member.Rejected);
            idealSeconds = checked(idealSeconds + member.IdealProductionSeconds);
        }
        return new(good, rejected, idealSeconds);
    }
}

/// <summary>Read-only, exact-cut qualification evidence, never an effective report.</summary>
public sealed record SupervisorReplacementPairedCutPreview(
    Guid PreparationId, ProductionReferenceTimePublicationCut Cut,
    ShiftOccurrenceId CorrectedOccurrence, ProductionDayId ProductionDayId,
    IReadOnlyList<SupervisorReplacementCutMember> OriginalDayMembers,
    IReadOnlyList<SupervisorReplacementCutMember> ProspectiveDayMembers)
{
    public SupervisorReplacementCutTotals OriginalShift => SupervisorReplacementCutTotals.Sum(
        OriginalDayMembers.Where(member => member.Occurrence == CorrectedOccurrence));
    public SupervisorReplacementCutTotals ProspectiveShift => SupervisorReplacementCutTotals.Sum(
        ProspectiveDayMembers.Where(member => member.Occurrence == CorrectedOccurrence));
    public SupervisorReplacementCutTotals OriginalDay => SupervisorReplacementCutTotals.Sum(OriginalDayMembers);
    public SupervisorReplacementCutTotals ProspectiveDay => SupervisorReplacementCutTotals.Sum(ProspectiveDayMembers);
}

/// <summary>
/// Proves complete quantity/reference-time membership at the caller's exact completed
/// pair, and substitutes one reviewed operand set in an isolated projection.
/// Never mutates production, aggregation, reference-time or reporting authority.
/// </summary>
public sealed class SqlServerSupervisorReplacementPairedCutReader(string connectionString)
{
    public async Task<SupervisorReplacementPairedCutPreview> ReadAsync(Guid preparationId,
        ProductionReferenceTimePublicationCut expectedCut, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedCut);
        if (preparationId == Guid.Empty)
            throw new ArgumentException("Preparation identity required.", nameof(preparationId));
        var preparation = await new SqlServerSupervisorReplacementPreparationStore(connectionString)
            .ReadAsync(preparationId, cancellationToken)
            ?? throw new InvalidOperationException("Replacement preparation unavailable.");
        var request = preparation.Request;
        var preview = preparation.Preview;
        if (request.AggregationCut != expectedCut.AggregationRevision)
            throw new InvalidOperationException("Replacement preparation is bound to a different aggregation cut.");

        // The exact original must have its canonical frozen-standard outcome at
        // the supplied paired cut. Equal duration alone is not sufficient.
        var proof = await new SqlServerCompletedShiftIdealTimeReader(connectionString)
            .ReadAtReferenceTimeCutAsync(request.AggregationCut, request.MachineId, request.Occurrence, cancellationToken);
        if (proof is null || proof.Cut != expectedCut || proof.Completion.PublicationId != request.OriginalPublicationId ||
            proof.Completion.GoodQuantity != preview.OriginalGood ||
            proof.Completion.RejectedQuantity != preview.OriginalRejected ||
            proof.Completion.IdealCycleSeconds != preview.OriginalIdealCycleSeconds ||
            proof.Completion.IdealProductionSeconds != preview.OriginalIdealProductionSeconds)
            throw new InvalidOperationException("Exact original paired-cut proof unavailable or inconsistent.");

        var day = proof.ProductionDayId;
        var inventory = await new SqlServerMetricAggregationStore(connectionString)
            .ReadProductionQuantitySourceCutAsync(request.AggregationCut, request.MachineId,
                new OperationalMetricPeriodId.ProductionDay(day), cancellationToken);
        var sourceIds = inventory.Sources.Select(source => source.Evidence.Id).ToArray();
        if (sourceIds.Length == 0 || sourceIds.Distinct().Count() != sourceIds.Length)
            throw new InvalidOperationException("Production day quantity membership is missing or duplicated.");
        var outcomes = await new SqlServerProductionReferenceTimeOutcomeStore(connectionString)
            .ReadAtRevisionAsync(expectedCut.MetricAggregationProcessorId, expectedCut.ReferenceTimeRevision,
                cancellationToken, sourceIds);
        if (outcomes.Count != sourceIds.Length ||
            outcomes.Select(item => item.Resolution.SourceQuantityEvidenceId).Distinct().Count() != sourceIds.Length)
            throw new InvalidOperationException("Reference-time membership does not match the production day quantity cut.");
        var bySource = outcomes.ToDictionary(item => item.Resolution.SourceQuantityEvidenceId,
            item => item.Resolution);

        var rootId = new ProductionQuantityEvidenceId($"supervisor-publication:{request.OriginalPublicationId:D}");
        var original = new List<SupervisorReplacementCutMember>(sourceIds.Length);
        var prospective = new List<SupervisorReplacementCutMember>(sourceIds.Length);
        var matchedRoot = false;
        foreach (var source in inventory.Sources)
        {
            var quantity = source.Evidence;
            if (!bySource.TryGetValue(quantity.Id, out var outcome) ||
                outcome.Status != ProductionReferenceTimeResolutionStatus.Resolved ||
                outcome.IdealDurationSeconds is not { } idealSeconds || idealSeconds < 0 ||
                quantity.PartCountIncrement is not { } produced || quantity.GoodQuantity is not { } good ||
                quantity.RejectedQuantity is not { } rejected || good < 0 || rejected < 0 ||
                (long)good + rejected != produced ||
                source.ProductionDayId != day || outcome.ProductionDayId != day ||
                outcome.CompanyId != quantity.CompanyId || outcome.SiteId != quantity.SiteId ||
                outcome.MachineId != request.MachineId || quantity.MachineId != request.MachineId ||
                outcome.PartId != quantity.PartId || outcome.OperationId != quantity.OperationId ||
                outcome.ShiftOccurrenceId != source.ShiftOccurrenceId || outcome.OccurredAtUtc != quantity.OccurredAtUtc ||
                outcome.ProducedUnits != produced)
                throw new InvalidOperationException("Production day contains incomplete or inconsistent quantity/reference-time membership.");

            var member = new SupervisorReplacementCutMember(quantity.Id, null, source.ShiftOccurrenceId,
                day, good, rejected, idealSeconds);
            original.Add(member);
            if (quantity.Id == rootId)
            {
                if (matchedRoot || source.ShiftOccurrenceId != request.Occurrence ||
                    good != preview.OriginalGood || rejected != preview.OriginalRejected ||
                    idealSeconds != preview.OriginalIdealProductionSeconds)
                    throw new InvalidOperationException("Original source disagrees with the reviewed preparation.");
                matchedRoot = true;
                prospective.Add(member with { ReplacementCandidateId = request.CandidateId,
                    Good = preview.ReplacementGood, Rejected = preview.ReplacementRejected,
                    IdealProductionSeconds = preview.ReplacementIdealProductionSeconds });
            }
            else
            {
                if (source.ShiftOccurrenceId == request.Occurrence)
                    throw new InvalidOperationException("Corrected shift contains another quantity population.");
                prospective.Add(member);
            }
        }
        if (!matchedRoot)
            throw new InvalidOperationException("Reviewed original source is absent from the production day cut.");

        var result = new SupervisorReplacementPairedCutPreview(preparationId, expectedCut, request.Occurrence, day,
            original.AsReadOnly(), prospective.AsReadOnly());
        // Materialize totals here so numeric overflow cannot escape qualification as a successful result.
        _ = result.OriginalDay.Produced;
        _ = result.ProspectiveDay.Produced;
        return result;
    }
}
