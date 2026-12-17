using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerSupervisorPublicationReplacementTests
{
    [Fact]
    public async Task ReplacementLineageDoesNotChangeEffectivePublicationAndRejectsConflicts()
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var machine = Guid.NewGuid();
        var completion = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var day = new ProductionDayId(new SiteId("COR02-SITE"), new DateOnly(2026, 1, 1));
        var line = new ProductionLineId("COR02-LINE");
        var occurrence = new ShiftOccurrenceId(day.SiteId, new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"), start, start.AddHours(8));
        var roster = new MachineShiftOccurrenceRoster(new MachineId(machine), line, day,
            new MachineShiftOccurrenceRosterRevision(1),
            [new MachineShiftOccurrenceOwnership(new MachineId(machine), line, occurrence, day)]);
        await new SqlServerMachineShiftOccurrenceRosterStore(database.ConnectionString)
            .CommitAsync(new MachineShiftOccurrenceRosterCommit(null, roster), CancellationToken.None);
        await using (var setup = new SqlCommand("""
            DECLARE @entry uniqueidentifier = NEWID(), @decision uniqueidentifier = NEWID();
            INSERT dbo.SupervisorProductionEntry
                (EntryId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                 ShiftEndsAtUtc, ProductionOrder, PartNumber, Operation, EnteredBy, RecordedAtUtc,
                 GoodQuantity, RejectedQuantity)
            VALUES (@entry, @machine, N'assignment', N'shift', '2026-01-01T00:00:00+00:00',
                    '2026-01-01T08:00:00+00:00', N'WO', N'PART', N'OP', N'operator',
                    '2026-01-01T08:01:00+00:00', 450, 50);
            INSERT dbo.SupervisorProductionEntryReview
                (EntryId, DecisionId, Decision, Reason, ReviewedBy, ReviewedAtUtc)
            VALUES (@entry, @decision, N'Approved', N'Review', N'reviewer', '2026-01-01T08:03:00+00:00');
            INSERT dbo.SupervisorShiftCompletion
                (CompletionRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                 ShiftEndsAtUtc, RevisionNumber, IsCompleted, RecordedBy, RecordedAtUtc, Reason)
            VALUES (@completion, @machine, N'assignment', N'shift', '2026-01-01T00:00:00+00:00',
                    '2026-01-01T08:00:00+00:00', 1, 1, N'operator', '2026-01-01T08:04:00+00:00', NULL);
            INSERT dbo.SupervisorCompletionEvidence
                (CompletionRevisionId, EntryId, EvidenceId, DecisionId, GoodQuantity, RejectedQuantity, IdealCycleSeconds)
            VALUES (@completion, @entry, @entry, @decision, 450, 50, 50);
            INSERT dbo.LocalUser (UserId, Username, PasswordSalt, PasswordHash, Iterations, RoleName, IsActive)
            VALUES (@actor, N'cor02-admin', CONVERT(binary(32), 0), CONVERT(binary(32), 0),
                100000, N'Administrator', 1);
            """, connection))
        {
            setup.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
            setup.Parameters.Add("@completion", SqlDbType.UniqueIdentifier).Value = completion;
            setup.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
            await setup.ExecuteNonQueryAsync();
        }

        var publisher = new SqlServerSupervisorAuthoritativePublicationWriter(database.ConnectionString);
        Assert.True(await publisher.PublishAsync(completion));
        var reader = new SqlServerSupervisorPublicationSourceReader(database.ConnectionString);
        var original = Assert.Single(await reader.ReadAsync(new MachineId(machine), null, 10));
        Assert.Equal(450, original.GoodQuantity);
        Assert.Equal(50, original.RejectedQuantity);

        var request = new SupervisorPublicationReplacementRequest(Guid.NewGuid(), completion, completion,
            machine, 460, 20, 45m, actor, "Corrected declaration");
        var store = new SqlServerSupervisorPublicationReplacementStore(database.ConnectionString);
        Assert.Equal(51151, (await Assert.ThrowsAsync<SqlException>(() =>
            store.AppendAsync(request with { ActorUserId = Guid.NewGuid() }))).Number);
        Assert.Equal(51152, (await Assert.ThrowsAsync<SqlException>(() =>
            store.AppendAsync(request with { MachineId = Guid.NewGuid() }))).Number);
        await Assert.ThrowsAsync<ArgumentException>(() => store.AppendAsync(request with { GoodQuantity = -1 }));
        Assert.True(await store.AppendAsync(request));
        // Establish the original canonical contribution ledger through real input
        // and aggregation writers, not a fabricated preview or an additive candidate.
        var quantity = new ProductionQuantityEvidence
        {
            Id = new ProductionQuantityEvidenceId($"supervisor-publication:{completion:D}"),
            CompanyId = new CompanyId("COR02-COMPANY"), SiteId = day.SiteId, ProductionLineId = line,
            MachineId = new MachineId(machine), ShiftId = occurrence.ShiftId,
            ProductionContextAssignmentId = new ProductionContextAssignmentId("COR02-CONTEXT"),
            ProductionOrderId = new ProductionOrderId("WO"), PartId = new PartId("PART"),
            OperationId = new OperationId("OP"), OccurredAtUtc = occurrence.EndsAtUtc.AddTicks(-1),
            PartCountIncrement = 500, GoodQuantity = 450, RejectedQuantity = 50
        };
        var inputStore = new SqlServerMetricInputStore(database.ConnectionString);
        var stream = MetricInputStreamId.ForMachine(new MachineId(machine));
        var inputs = new List<PositionedMetricInputFact>();
        foreach (var fact in DurableMetricInputFactDeriver.Derive([], [quantity]))
            inputs.Add(await inputStore.AppendAsync(new DurableMetricInputAppend(stream,
                fact with { ShiftScheduleAssignmentId = occurrence.ShiftScheduleAssignmentId }, occurrence, day),
                CancellationToken.None));
        var processor = new MetricAggregationProcessorId("COR03-preview");
        var checkpoint = new MetricAggregationCheckpoint(processor, stream, inputs[^1].Position);
        var aggregateStore = new SqlServerMetricAggregationStore(database.ConnectionString);
        await aggregateStore.CommitAsync(new MetricAggregationCommit(processor, null, checkpoint, inputs),
            CancellationToken.None);

        var previews = new SqlServerSupervisorPublicationReplacementPreviewReader(database.ConnectionString);
        var preview = await previews.ReadAsync(checkpoint, new MachineId(machine), occurrence, completion, request.CandidateId);
        Assert.Equal(500, preview.OriginalProduced);
        Assert.Equal(480, preview.ReplacementProduced);
        Assert.Equal(25000m, preview.OriginalIdealProductionSeconds);
        Assert.Equal(21600m, preview.ReplacementIdealProductionSeconds);
        Assert.Equal(460, preview.ReplacementGood);
        Assert.Equal(20, preview.ReplacementRejected);
        Assert.Equal(preview, await previews.ReadAsync(checkpoint, new MachineId(machine), occurrence,
            completion, request.CandidateId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => previews.ReadAsync(checkpoint, new MachineId(machine),
            occurrence, completion, Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => previews.ReadAsync(checkpoint, new MachineId(machine),
            occurrence, Guid.NewGuid(), request.CandidateId));
        var wrongOccurrence = new ShiftOccurrenceId(day.SiteId, occurrence.ShiftScheduleAssignmentId,
            occurrence.ShiftId, occurrence.StartsAtUtc, occurrence.EndsAtUtc.AddMinutes(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => previews.ReadAsync(checkpoint, new MachineId(machine),
            wrongOccurrence, completion, request.CandidateId));

        // A new instance sees the same durable identity and retries without a new row.
        store = new SqlServerSupervisorPublicationReplacementStore(database.ConnectionString);
        Assert.False(await store.AppendAsync(request));
        Assert.Equal(51153, (await Assert.ThrowsAsync<SqlException>(() =>
            store.AppendAsync(request with { RejectedQuantity = 21 }))).Number);
        var second = request with { CandidateId = Guid.NewGuid(), ExpectedPredecessorId = request.CandidateId };
        Assert.Equal(51154, (await Assert.ThrowsAsync<SqlException>(() =>
            store.AppendAsync(second with { ExpectedPredecessorId = completion }))).Number);
        var competing = second with { CandidateId = Guid.NewGuid() };
        async Task<bool> TryAppendAsync(SupervisorPublicationReplacementRequest candidate)
        {
            try { return await store.AppendAsync(candidate); }
            catch (SqlException error) when (error.Number == 51154) { return false; }
        }
        var results = await Task.WhenAll(TryAppendAsync(second), TryAppendAsync(competing));
        Assert.Single(results, value => value);
        await Assert.ThrowsAsync<InvalidOperationException>(() => previews.ReadAsync(checkpoint, new MachineId(machine),
            occurrence, completion, request.CandidateId));
        var winner = results[0] ? second : competing;
        var later = await previews.ReadAsync(checkpoint, new MachineId(machine), occurrence, completion, winner.CandidateId);
        Assert.Equal(2, later.CandidateRevision);
        Assert.Equal(480, later.ReplacementProduced);
        var canonicalCut = await new SqlServerProductionQuantitySourceInventoryReader(database.ConnectionString)
            .ReadAsync(checkpoint, new MachineId(machine), occurrence);
        var canonicalSource = Assert.Single(canonicalCut.Sources);
        Assert.Equal(quantity.Id, canonicalSource.Evidence.Id);
        Assert.Equal(500, canonicalSource.Evidence.PartCountIncrement);
        var shiftAggregate = await aggregateStore.ReadShiftAggregateAsync(processor,
            new ShiftMetricAggregateKey(new MachineId(machine), occurrence, MetricInputFactKeys.PartCountIncrement),
            CancellationToken.None);
        Assert.NotNull(shiftAggregate);
        Assert.Equal(500m, shiftAggregate.Value);
        Assert.False(await store.AppendAsync(request));
        Assert.True(await publisher.PublishAsync(completion));

        var reopen = new SupervisorShiftCompletionRevision(Guid.NewGuid(), machine, "assignment", "shift",
            start, start.AddHours(8), 2, false, "operator", "Correction");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new SqlServerSupervisorShiftCompletionStore(database.ConnectionString).AppendAsync(reopen, completion));
        Assert.Contains("Published production requires", error.Message, StringComparison.Ordinal);

        var effective = Assert.Single(await reader.ReadAsync(new MachineId(machine), null, 10));
        Assert.Equal(original, effective);
        Assert.Equal(500, effective.GoodQuantity + effective.RejectedQuantity);
        Assert.Empty(await reader.ReadAsync(new MachineId(machine), original.Position, 10));
        await using var check = new SqlCommand("""
            SELECT RevisionNumber, PreviousCandidateId, GoodQuantity + RejectedQuantity
            FROM dbo.SupervisorPublicationReplacement WHERE OriginalPublicationId = @root ORDER BY RevisionNumber;
            SELECT COUNT_BIG(*) FROM dbo.SupervisorAcceptedShiftProduction WHERE MachineId = @machine;
            """, connection);
        check.Parameters.Add("@root", SqlDbType.UniqueIdentifier).Value = completion;
        check.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
        await using var rows = await check.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        Assert.Equal(1, rows.GetInt32(0));
        Assert.True(rows.IsDBNull(1));
        Assert.Equal(480L, rows.GetInt64(2));
        Assert.True(await rows.ReadAsync());
        Assert.Equal(2, rows.GetInt32(0));
        Assert.Equal(request.CandidateId, rows.GetGuid(1));
        Assert.Equal(480L, rows.GetInt64(2));
        Assert.False(await rows.ReadAsync());
        Assert.True(await rows.NextResultAsync());
        Assert.True(await rows.ReadAsync());
        Assert.Equal(1L, rows.GetInt64(0));
    }
}
