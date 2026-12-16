using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Read frozen completion operands linked to an accepted publication.
// This is not itself a canonical reference-time fact writer.
public sealed class SqlServerCompletedShiftIdealTimeReader(string connectionString)
{
    public sealed record Evidence(Guid PublicationId, Guid CompletionRevisionId,
        long ProducedQuantity, decimal IdealCycleSeconds, decimal IdealProductionSeconds,
        long GoodQuantity, long RejectedQuantity)
    {
        public string? ProductionOrder { get; init; }
        public string? PartNumber { get; init; }
        public string? Operation { get; init; }
    }

    public async Task<Evidence?> ReadAsync(Guid publicationId, CancellationToken cancellationToken = default)
    {
        if (publicationId == Guid.Empty) throw new ArgumentException("Publication identity required.", nameof(publicationId));
        return await ReadCoreAsync(publicationId, null, cancellationToken);
    }

    public async Task<Evidence?> ReadForShiftAsync(Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset startsAtUtc, DateTimeOffset endsAtUtc, CancellationToken cancellationToken = default)
    {
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 || startsAtUtc.Offset != TimeSpan.Zero ||
            endsAtUtc.Offset != TimeSpan.Zero || endsAtUtc <= startsAtUtc)
            throw new ArgumentException("Invalid exact shift occurrence.");
        return await ReadCoreAsync(null, new ShiftScope(machineId, assignmentId, shiftId, startsAtUtc, endsAtUtc), cancellationToken);
    }

    /// <summary>Completion, canonical quantity, and its matching frozen standard outcome at an exact pair of cuts.</summary>
    public sealed record ReferenceTimeEvidence(Evidence Completion, ProductionDayId ProductionDayId,
        ProductionReferenceTimePublicationCut Cut);

    /// <summary>Bind a current frozen completion to its exact canonical quantity source at an
    /// immutable aggregation cut. This is not proof of reference-time or full OEE qualification.</summary>
    public async Task<Evidence?> ReadAtAggregationCutAsync(MetricAggregationCheckpoint checkpoint,
        MachineId machineId, ShiftOccurrenceId occurrence, CancellationToken cancellationToken = default)
    {
        var proof = await ReadMatchingQuantityAsync(checkpoint, machineId, occurrence, cancellationToken);
        if (proof is null) return null;
        return await StillCurrentAsync(proof.Completion, machineId, occurrence, cancellationToken)
            ? proof.Completion : null;
    }

    /// <summary>Require the completed canonical reference-time transition and the particular
    /// frozen supervisor standard, not merely an equal calculated duration.</summary>
    public async Task<ReferenceTimeEvidence?> ReadAtReferenceTimeCutAsync(MetricAggregationCheckpoint checkpoint,
        MachineId machineId, ShiftOccurrenceId occurrence, CancellationToken cancellationToken = default)
    {
        var proof = await ReadMatchingQuantityAsync(checkpoint, machineId, occurrence, cancellationToken);
        if (proof is null) return null;

        var transition = await new SqlServerProductionReferenceTimePublicationTransitionStore(connectionString)
            .ReadAsync(checkpoint.ProcessorId, checkpoint.Position, cancellationToken);
        if (transition is not { IsCompleted: true, CompletedReferenceTimeRevision: { } revision } || revision.Value == 0)
            return null;

        var source = proof.Source;
        var quantity = source.Evidence;
        var published = await new SqlServerProductionReferenceTimeOutcomeStore(connectionString)
            .ReadAtRevisionAsync(checkpoint.ProcessorId, revision, cancellationToken, [quantity.Id]);
        if (published.Count != 1) return null;
        var outcome = published[0].Resolution;
        if (outcome.Status != ProductionReferenceTimeResolutionStatus.Resolved ||
            outcome.SourceQuantityEvidenceId != quantity.Id ||
            outcome.CompanyId != quantity.CompanyId || outcome.SiteId != quantity.SiteId ||
            outcome.MachineId != quantity.MachineId || outcome.PartId != quantity.PartId ||
            outcome.OperationId != quantity.OperationId || outcome.ShiftOccurrenceId != occurrence ||
            outcome.ProductionDayId != source.ProductionDayId || outcome.OccurredAtUtc != quantity.OccurredAtUtc ||
            outcome.ProducedUnits != quantity.PartCountIncrement ||
            outcome.SelectedStandardVersionId != quantity.Id.Value ||
            outcome.SelectedStandardSourceReference != quantity.Id.Value ||
            outcome.IdealDurationSeconds != proof.Completion.IdealProductionSeconds)
            return null;

        // The current completion can change while reading the immutable paired cut.
        if (!await StillCurrentAsync(proof.Completion, machineId, occurrence, cancellationToken))
            return null;
        return new ReferenceTimeEvidence(proof.Completion, source.ProductionDayId,
            new ProductionReferenceTimePublicationCut(checkpoint, revision));
    }

    private sealed record QuantityProof(Evidence Completion, ProductionQuantitySourceEntry Source);

    private async Task<QuantityProof?> ReadMatchingQuantityAsync(MetricAggregationCheckpoint checkpoint,
        MachineId machineId, ShiftOccurrenceId occurrence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(occurrence);
        if (checkpoint.StreamId.MachineId != machineId)
            throw new ArgumentException("Source-cut machine must match the aggregation checkpoint stream machine.", nameof(machineId));

        var frozen = await ReadForShiftAsync(machineId.Value, occurrence.ShiftScheduleAssignmentId.Value,
            occurrence.ShiftId.Value, occurrence.StartsAtUtc, occurrence.EndsAtUtc, cancellationToken);
        if (frozen is null) return null;
        var cut = await new SqlServerProductionQuantitySourceInventoryReader(connectionString)
            .ReadAsync(checkpoint, machineId, occurrence, cancellationToken);
        if (cut.Sources.Count != 1) return null;
        var source = cut.Sources[0];
        var quantity = source.Evidence;
        if (source.ShiftOccurrenceId != occurrence ||
            quantity.Id.Value != $"supervisor-publication:{frozen.PublicationId:D}" ||
            quantity.MachineId != machineId || quantity.SiteId != occurrence.SiteId ||
            quantity.OccurredAtUtc != occurrence.EndsAtUtc.AddTicks(-1) ||
            quantity.ProductionOrderId?.Value != frozen.ProductionOrder ||
            quantity.PartId?.Value != frozen.PartNumber || quantity.OperationId?.Value != frozen.Operation ||
            quantity.PartCountIncrement != frozen.ProducedQuantity || quantity.GoodQuantity != frozen.GoodQuantity ||
            quantity.RejectedQuantity != frozen.RejectedQuantity)
            return null;
        return new QuantityProof(frozen, source);
    }

    private async Task<bool> StillCurrentAsync(Evidence frozen, MachineId machineId,
        ShiftOccurrenceId occurrence, CancellationToken cancellationToken) =>
        frozen == await ReadForShiftAsync(machineId.Value, occurrence.ShiftScheduleAssignmentId.Value,
            occurrence.ShiftId.Value, occurrence.StartsAtUtc, occurrence.EndsAtUtc, cancellationToken);

    private sealed record ShiftScope(Guid MachineId, string AssignmentId, string ShiftId, DateTimeOffset Starts, DateTimeOffset Ends);

    private async Task<Evidence?> ReadCoreAsync(Guid? publicationId, ShiftScope? scope, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT h.CompletionRevisionId, p.AcceptedProducedQuantity, s.IdealCycleSeconds, s.GoodQuantity, s.RejectedQuantity, p.PublicationId,
                p.ProductionOrder, p.PartNumber, p.Operation
            FROM dbo.SupervisorAcceptedShiftProduction p
            JOIN dbo.SupervisorAcceptedShiftProductionSource ps ON ps.PublicationId = p.PublicationId
            JOIN dbo.SupervisorProductionQualificationReceipt q ON q.ReceiptId = ps.ReceiptId
            JOIN dbo.SupervisorShiftCompletion h ON h.MachineId = p.MachineId
                AND h.ShiftScheduleAssignmentId = p.ShiftScheduleAssignmentId
                AND h.ShiftId = p.ShiftId AND h.ShiftStartsAtUtc = p.ShiftStartsAtUtc
                AND h.ShiftEndsAtUtc = p.ShiftEndsAtUtc
            JOIN dbo.SupervisorCompletionEvidence s ON s.CompletionRevisionId = h.CompletionRevisionId
                AND s.EvidenceId = q.EvidenceId AND s.GoodQuantity = q.GoodQuantity
                AND s.RejectedQuantity = q.RejectedQuantity
            JOIN dbo.SupervisorProductionEntry e ON e.EntryId = s.EntryId
                AND e.MachineId = h.MachineId AND e.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                AND e.ShiftId = h.ShiftId AND e.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                AND e.ShiftEndsAtUtc = h.ShiftEndsAtUtc
            LEFT JOIN dbo.SupervisorProductionEntryRevision r ON r.EntryId = e.EntryId AND r.RevisionId = s.EvidenceId
            LEFT JOIN dbo.SupervisorProductionEntryReview review ON review.EntryId = e.EntryId
            LEFT JOIN dbo.SupervisorProductionEntryRevisionReview revisionReview ON revisionReview.RevisionId = r.RevisionId
            WHERE ((@publication IS NOT NULL AND p.PublicationId = @publication)
                OR (@publication IS NULL AND p.MachineId = @machine AND p.ShiftScheduleAssignmentId = @assignment
                    AND p.ShiftId = @shift AND p.ShiftStartsAtUtc = @starts AND p.ShiftEndsAtUtc = @ends))
                AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedShiftProductionSource otherSource
                    WHERE otherSource.PublicationId = p.PublicationId AND otherSource.ReceiptId <> q.ReceiptId)
                AND p.Coverage = N'Complete'
                AND p.QuantityUnit = N'pieces' AND q.QuantityUnit = N'pieces'
                AND q.QualificationDecision = N'Qualified'
                AND q.MachineId = p.MachineId AND q.ShiftScheduleAssignmentId = p.ShiftScheduleAssignmentId
                AND q.ShiftId = p.ShiftId AND q.ShiftStartsAtUtc = p.ShiftStartsAtUtc
                AND q.ShiftEndsAtUtc = p.ShiftEndsAtUtc
                AND q.ProductionOrder = p.ProductionOrder AND q.PartNumber = p.PartNumber AND q.Operation = p.Operation
                AND q.EvidenceKind = CASE WHEN r.RevisionId IS NULL THEN N'SupervisorEntry' ELSE N'SupervisorRevision' END
                AND q.ProductionOrder = COALESCE(r.ProductionOrder, e.ProductionOrder)
                AND q.PartNumber = COALESCE(r.PartNumber, e.PartNumber)
                AND q.Operation = COALESCE(r.Operation, e.Operation)
                AND ((r.RevisionId IS NULL AND s.EvidenceId = e.EntryId AND review.DecisionId = s.DecisionId
                    AND review.Decision = N'Approved'
                    AND e.RecordedAtUtc <= review.ReviewedAtUtc AND review.ReviewedAtUtc <= h.RecordedAtUtc
                    AND e.GoodQuantity = s.GoodQuantity AND e.RejectedQuantity = s.RejectedQuantity)
                    OR (r.RevisionId IS NOT NULL AND revisionReview.DecisionId = s.DecisionId
                    AND revisionReview.Decision = N'Approved'
                    AND r.RevisedAtUtc <= revisionReview.ReviewedAtUtc AND revisionReview.ReviewedAtUtc <= h.RecordedAtUtc
                    AND r.GoodQuantity = s.GoodQuantity AND r.RejectedQuantity = s.RejectedQuantity))
                AND ((p.AuthorityReference = @supervisorAuthority AND q.AuthorityReference = @supervisorAuthority
                    AND p.PublicationId = q.ReceiptId AND p.PublicationId = h.CompletionRevisionId
                    AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedProductionVerification v WHERE v.ReceiptId = q.ReceiptId))
                    OR (p.AuthorityReference <> @supervisorAuthority
                    AND EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedProductionVerification v
                        WHERE v.ReceiptId = q.ReceiptId AND v.Coverage = N'Complete'
                            AND v.VerifiedProducedQuantity = q.ProducedQuantity
                            AND v.AuthorityReference = p.AuthorityReference AND q.AuthorityReference <> v.AuthorityReference
                            AND q.QualifiedAtUtc <= v.VerifiedAtUtc AND v.VerifiedAtUtc <= p.PublishedAtUtc)))
                AND p.AcceptedProducedQuantity = q.ProducedQuantity
                AND q.ProducedQuantity = s.GoodQuantity + s.RejectedQuantity
                AND h.IsCompleted = 1 AND h.ShiftEndsAtUtc <= h.RecordedAtUtc
                AND h.RecordedAtUtc <= q.QualifiedAtUtc
                AND q.QualifiedAtUtc <= p.PublishedAtUtc
                AND NOT EXISTS (SELECT 1 FROM dbo.SupervisorShiftCompletion newer
                    WHERE newer.MachineId = h.MachineId AND newer.ShiftScheduleAssignmentId = h.ShiftScheduleAssignmentId
                    AND newer.ShiftId = h.ShiftId AND newer.ShiftStartsAtUtc = h.ShiftStartsAtUtc
                    AND newer.ShiftEndsAtUtc = h.ShiftEndsAtUtc AND newer.RevisionNumber > h.RevisionNumber);
            """;
        command.Parameters.Add("@supervisorAuthority", SqlDbType.NVarChar, 200).Value = SqlServerSupervisorAuthoritativePublicationWriter.Authority;
        command.Parameters.Add("@publication", SqlDbType.UniqueIdentifier).Value = (object?)publicationId ?? DBNull.Value;
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = (object?)scope?.MachineId ?? DBNull.Value;
        command.Parameters.Add("@assignment", SqlDbType.NVarChar, 200).Value = (object?)scope?.AssignmentId ?? DBNull.Value;
        command.Parameters.Add("@shift", SqlDbType.NVarChar, 200).Value = (object?)scope?.ShiftId ?? DBNull.Value;
        command.Parameters.Add("@starts", SqlDbType.DateTimeOffset).Value = (object?)scope?.Starts ?? DBNull.Value;
        command.Parameters.Add("@ends", SqlDbType.DateTimeOffset).Value = (object?)scope?.Ends ?? DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var completion = reader.GetGuid(0);
        var quantity = reader.GetInt64(1);
        var sqlCycle = reader.GetSqlDecimal(2);
        decimal cycle;
        try { cycle = sqlCycle.Value; }
        catch (OverflowException) { return null; }
        var good = reader.GetInt64(3);
        var rejected = reader.GetInt64(4);
        var acceptedPublicationId = reader.GetGuid(5);
        if (reader.IsDBNull(6) || reader.IsDBNull(7) || reader.IsDBNull(8)) return null;
        var productionOrder = reader.GetString(6);
        var partNumber = reader.GetString(7);
        var operation = reader.GetString(8);
        if (await reader.ReadAsync(cancellationToken)) return null;
        if (quantity < 0 || cycle <= 0 || good < 0 || rejected < 0 || good > quantity || rejected != quantity - good) return null;
        // SQL decimal(38,12) and bigint can exceed the CLR decimal product range.
        if (quantity != 0 && cycle > decimal.MaxValue / quantity) return null;
        try
        {
            return new Evidence(acceptedPublicationId, completion, quantity, cycle, quantity * cycle, good, rejected)
            {
                ProductionOrder = productionOrder, PartNumber = partNumber, Operation = operation,
            };
        }
        catch (OverflowException) { return null; }
    }
}
