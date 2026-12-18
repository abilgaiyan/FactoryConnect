using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Core;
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
        var reviewer = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var day = new ProductionDayId(new SiteId("COR02-SITE"), new DateOnly(2026, 1, 1));
        var line = new ProductionLineId("COR02-LINE");
        var occurrence = new ShiftOccurrenceId(day.SiteId, new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"), start, start.AddHours(8));
        var otherOccurrence = new ShiftOccurrenceId(day.SiteId, occurrence.ShiftScheduleAssignmentId,
            new ShiftId("shift-2"), occurrence.EndsAtUtc, occurrence.EndsAtUtc.AddHours(8));
        var roster = new MachineShiftOccurrenceRoster(new MachineId(machine), line, day,
            new MachineShiftOccurrenceRosterRevision(1),
            [new MachineShiftOccurrenceOwnership(new MachineId(machine), line, occurrence, day),
             new MachineShiftOccurrenceOwnership(new MachineId(machine), line, otherOccurrence, day)]);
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
                100000, N'Administrator', 1),
                (@reviewer, N'cor03-reviewer', CONVERT(binary(32), 0), CONVERT(binary(32), 0),
                100000, N'Administrator', 1);
            """, connection))
        {
            setup.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = machine;
            setup.Parameters.Add("@completion", SqlDbType.UniqueIdentifier).Value = completion;
            setup.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
            setup.Parameters.Add("@reviewer", SqlDbType.UniqueIdentifier).Value = reviewer;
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
        var otherQuantity = quantity with
        {
            Id = new ProductionQuantityEvidenceId("cor03-unaffected"),
            ShiftId = otherOccurrence.ShiftId, PartId = new PartId("OTHER-PART"),
            OccurredAtUtc = otherOccurrence.EndsAtUtc.AddTicks(-1),
            PartCountIncrement = 100, GoodQuantity = 90, RejectedQuantity = 10
        };
        foreach (var fact in DurableMetricInputFactDeriver.Derive([], [otherQuantity]))
            inputs.Add(await inputStore.AppendAsync(new DurableMetricInputAppend(stream,
                fact with { ShiftScheduleAssignmentId = otherOccurrence.ShiftScheduleAssignmentId }, otherOccurrence, day),
                CancellationToken.None));
        // Real duration inputs at the same committed cut, with unchanged time
        // populations on both occurrences. No fabricated OEE projection.
        foreach (var (shift, runningSeconds, plannedSeconds) in new[]
                 { (occurrence, 25000, 28000), (otherOccurrence, 10000, 20000) })
        {
            var running = new ProductionTimeEligibilityInterval
            {
                Id = new ProductionTimeEligibilityIntervalId(shift.ShiftId.Value + "-running"),
                SourceContextualizedActivityIntervalId = new ContextualizedActivityIntervalId(shift.ShiftId.Value + "-running"),
                CompanyId = quantity.CompanyId, SiteId = day.SiteId, ProductionLineId = line,
                MachineId = new MachineId(machine), State = MachineState.Running, ShiftId = shift.ShiftId,
                ShiftScheduleAssignmentId = shift.ShiftScheduleAssignmentId,
                StartsAtUtc = shift.StartsAtUtc, EndsAtUtc = shift.StartsAtUtc.AddSeconds(runningSeconds),
                IsPlannedProductionTime = true,
                PlannedProductionScheduleAssignmentId = new PlannedProductionScheduleAssignmentId("cor03-planned")
            };
            var idle = running with
            {
                Id = new ProductionTimeEligibilityIntervalId(shift.ShiftId.Value + "-idle"),
                SourceContextualizedActivityIntervalId = new ContextualizedActivityIntervalId(shift.ShiftId.Value + "-idle"),
                State = MachineState.Idle, StartsAtUtc = running.EndsAtUtc,
                EndsAtUtc = shift.StartsAtUtc.AddSeconds(plannedSeconds)
            };
            foreach (var fact in DurableMetricInputFactDeriver.Derive([running, idle], []))
                inputs.Add(await inputStore.AppendAsync(new DurableMetricInputAppend(stream, fact, shift, day),
                    CancellationToken.None));
        }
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

        var preparations = new SqlServerSupervisorReplacementPreparationStore(database.ConnectionString);
        var prepare = new SupervisorReplacementPreparationRequest(Guid.NewGuid(), completion, request.CandidateId,
            null, checkpoint, new MachineId(machine), occurrence, reviewer, "Independent correction review");
        Assert.Equal(51156, (await Assert.ThrowsAsync<SqlException>(() =>
            preparations.PrepareAsync(prepare with { ReviewerUserId = actor }))).Number);
        Assert.Null(await preparations.ReadAsync(prepare.PreparationId));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            preparations.PrepareAsync(prepare with { Occurrence = wrongOccurrence }));
        Assert.Null(await preparations.ReadAsync(prepare.PreparationId));
        // Force a failure after INSERT, then verify the transaction did not leave a receipt.
        await using (var inject = new SqlCommand("""
            CREATE TRIGGER dbo.TR_COR03_TestPreparationFailure ON dbo.SupervisorReplacementPreparation
            AFTER INSERT AS
            BEGIN
                THROW 51160, 'Injected preparation failure.', 1;
            END
            """, connection))
            await inject.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<SqlException>(() => preparations.PrepareAsync(prepare));
        Assert.Null(await preparations.ReadAsync(prepare.PreparationId));
        await using (var remove = new SqlCommand("DROP TRIGGER dbo.TR_COR03_TestPreparationFailure;", connection))
            await remove.ExecuteNonQueryAsync();
        Assert.True(await preparations.PrepareAsync(prepare));
        preparations = new SqlServerSupervisorReplacementPreparationStore(database.ConnectionString);
        Assert.False(await preparations.PrepareAsync(prepare));
        var prepared = await preparations.ReadAsync(prepare.PreparationId);
        Assert.NotNull(prepared);
        Assert.Equal(prepare, prepared.Request);
        Assert.Equal(1, prepared.RevisionNumber);
        Assert.Equal(preview, prepared.Preview);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            preparations.PrepareAsync(prepare with { ReviewReason = "Conflicting retry" }));
        Assert.Equal(51157, (await Assert.ThrowsAsync<SqlException>(() =>
            preparations.PrepareAsync(prepare with { PreparationId = Guid.NewGuid() }))).Number);

        // A preparation alone is not a completed paired-cut qualification.
        var paired = new SqlServerSupervisorReplacementPairedCutReader(database.ConnectionString);
        var emptyCut = new ProductionReferenceTimePublicationCut(checkpoint, ProductionReferenceTimeAuthorityRevision.Empty);
        await Assert.ThrowsAsync<InvalidOperationException>(() => paired.ReadAsync(prepare.PreparationId, emptyCut));
        var standards = new SqlServerProductionStandardAuthority(database.ConnectionString);
        var standardCut = await standards.ReadCurrentCutAsync();
        await standards.PublishAsync(new ProductionStandardVersion
        {
            VersionId = "cor03-unaffected-standard", SourceReference = "approved-other-standard",
            CompanyId = otherQuantity.CompanyId, SiteId = otherQuantity.SiteId, MachineId = otherQuantity.MachineId,
            PartId = new PartId("OTHER-PART"), OperationId = new OperationId("OP"),
            SecondsPerUnit = 30m, EffectiveFromUtc = otherOccurrence.StartsAtUtc,
            EffectiveToUtc = otherOccurrence.EndsAtUtc, PublishedRevision = standardCut.Revision + 1
        });
        var completedTransition = await new SqlServerProductionReferenceTimeConvergenceCoordinator(database.ConnectionString)
            .ConvergeAsync(checkpoint, new MachineId(machine), null);
        Assert.True(completedTransition.IsCompleted);
        var referenceRevision = completedTransition.CompletedReferenceTimeRevision
            ?? throw new InvalidDataException("Missing completed original reference-time revision.");
        var exactPair = new ProductionReferenceTimePublicationCut(checkpoint, referenceRevision);
        await Assert.ThrowsAsync<InvalidOperationException>(() => paired.ReadAsync(prepare.PreparationId, emptyCut));

        var pairedPreview = await paired.ReadAsync(prepare.PreparationId, exactPair);
        Assert.Equal(exactPair, pairedPreview.Cut);
        Assert.Equal(new SupervisorReplacementCutTotals(450, 50, 25000m), pairedPreview.OriginalShift);
        Assert.Equal(new SupervisorReplacementCutTotals(460, 20, 21600m), pairedPreview.ProspectiveShift);
        Assert.Equal(new SupervisorReplacementCutTotals(540, 60, 28000m), pairedPreview.OriginalDay);
        Assert.Equal(new SupervisorReplacementCutTotals(550, 30, 24600m), pairedPreview.ProspectiveDay);
        Assert.Equal(600L, pairedPreview.OriginalDay.Produced);
        Assert.Equal(580L, pairedPreview.ProspectiveDay.Produced);
        Assert.Equal(2, pairedPreview.ProspectiveDayMembers.Count);
        var corrected = Assert.Single(pairedPreview.ProspectiveDayMembers, item => item.Occurrence == occurrence);
        Assert.Equal(quantity.Id, corrected.OriginalSourceId);
        Assert.Equal(request.CandidateId, corrected.ReplacementCandidateId);
        var unaffected = Assert.Single(pairedPreview.OriginalDayMembers, item => item.Occurrence == otherOccurrence);
        Assert.Equal(unaffected, Assert.Single(pairedPreview.ProspectiveDayMembers, item => item.Occurrence == otherOccurrence));

        var oeeReader = new SqlServerSupervisorReplacementOeeQualificationReader(database.ConnectionString);
        await Assert.ThrowsAsync<InvalidOperationException>(() => oeeReader.ReadAsync(prepare.PreparationId,
            emptyCut, roster.Revision));
        await Assert.ThrowsAsync<InvalidOperationException>(() => oeeReader.ReadAsync(prepare.PreparationId,
            exactPair, new MachineShiftOccurrenceRosterRevision(2)));
        var oee = await oeeReader.ReadAsync(prepare.PreparationId, exactPair, roster.Revision);
        Assert.Equal(new AggregateOeeOperands(25000, 28000, 25000, 450, 500), oee.Shift.Original);
        Assert.Equal(new AggregateOeeOperands(25000, 28000, 21600, 460, 480), oee.Shift.Prospective);
        Assert.Equal(new AggregateOeeResult(0.89285714m, 1m, 0.9m, 0.80357143m), oee.Shift.OriginalOee);
        Assert.Equal(new AggregateOeeResult(0.89285714m, 0.864m, 0.95833333m, 0.73928571m), oee.Shift.ProspectiveOee);
        Assert.Equal(new AggregateOeeOperands(35000, 48000, 28000, 540, 600), oee.Day.Original);
        Assert.Equal(new AggregateOeeOperands(35000, 48000, 24600, 550, 580), oee.Day.Prospective);
        Assert.Equal(new AggregateOeeResult(0.72916667m, 0.8m, 0.9m, 0.525m), oee.Day.OriginalOee);
        Assert.Equal(new AggregateOeeResult(0.72916667m, 0.70285714m, 0.94827586m, 0.48599138m), oee.Day.ProspectiveOee);
        Assert.Equal(oee.Day.OriginalOee, oee.OriginalHistoricalDay);
        Assert.Equal(oee.Day.ProspectiveOee, oee.ProspectiveHistoricalDay);
        var otherOee = Assert.Single(oee.HistoricalDayOccurrences,
            item => item.Period == new OperationalMetricPeriodId.Shift(otherOccurrence));
        Assert.Equal(otherOee.Original, otherOee.Prospective);
        Assert.Equal(otherOee.OriginalOee, otherOee.ProspectiveOee);

        // Publish the original, real evaluated reporting projections through the
        // normal processing runtime; qualify the correction against reporting evidence.
        var catalog = new OperationalMetricDefinitionCatalog(BuiltInOperationalMetricDefinitions.All);
        async Task<OperationalMetricReportingSource> PublishOriginalAsync(MetricAggregationCheckpoint sourceCut)
        {
            var projectionId = new OperationalMetricProjectionProcessorId("cor03-report:" + sourceCut.StreamId.MachineId.Value);
            var batchSource = new CoherentOperationalMetricEvaluationBatchSource(catalog, aggregateStore, aggregateStore,
                sourceCut.ProcessorId, sourceCut.StreamId, OperationalMetricEvaluationContextKey.Unpartitioned);
            var runtime = new OperationalMetricProjectionProcessingRuntime(projectionId, sourceCut.ProcessorId,
                sourceCut.StreamId, batchSource, new OperationalMetricProjectionFactory(catalog, projectionId),
                new SqlServerOperationalMetricProjectionStore(database.ConnectionString));
            Assert.True(await runtime.RunCycleAsync() > 0);
            return new OperationalMetricReportingSource(sourceCut.StreamId.MachineId, projectionId);
        }
        var reportingSource = await PublishOriginalAsync(checkpoint);
        var selectedCorrection = new ProductionDayShiftReportingSource(reportingSource, day);
        var selected = new SupervisorReplacementReportingSelection(selectedCorrection, exactPair, roster.Revision);

        // A second machine on another line contributes untouched canonical reporting.
        var remoteMachine = new MachineId(Guid.NewGuid());
        var remoteLine = new ProductionLineId("COR03-OTHER-LINE");
        var remoteRoster = new MachineShiftOccurrenceRoster(remoteMachine, remoteLine, day,
            new MachineShiftOccurrenceRosterRevision(1),
            [new MachineShiftOccurrenceOwnership(remoteMachine, remoteLine, occurrence, day)]);
        await new SqlServerMachineShiftOccurrenceRosterStore(database.ConnectionString)
            .CommitAsync(new MachineShiftOccurrenceRosterCommit(null, remoteRoster), CancellationToken.None);
        var remoteQuantity = otherQuantity with
        {
            Id = new ProductionQuantityEvidenceId("cor03-other-machine"),
            MachineId = remoteMachine, ProductionLineId = remoteLine, ShiftId = occurrence.ShiftId,
            OccurredAtUtc = occurrence.EndsAtUtc.AddTicks(-1),
            PartCountIncrement = 200, GoodQuantity = 180, RejectedQuantity = 20
        };
        var remoteRunning = new ProductionTimeEligibilityInterval
        {
            Id = new ProductionTimeEligibilityIntervalId("cor03-remote-running"),
            SourceContextualizedActivityIntervalId = new ContextualizedActivityIntervalId("cor03-remote-running"),
            CompanyId = quantity.CompanyId, SiteId = day.SiteId, ProductionLineId = remoteLine,
            MachineId = remoteMachine, State = MachineState.Running, ShiftId = occurrence.ShiftId,
            ShiftScheduleAssignmentId = occurrence.ShiftScheduleAssignmentId,
            StartsAtUtc = occurrence.StartsAtUtc, EndsAtUtc = occurrence.StartsAtUtc.AddSeconds(10000),
            IsPlannedProductionTime = true,
            PlannedProductionScheduleAssignmentId = new PlannedProductionScheduleAssignmentId("cor03-remote-planned")
        };
        var remoteIdle = remoteRunning with
        {
            Id = new ProductionTimeEligibilityIntervalId("cor03-remote-idle"),
            SourceContextualizedActivityIntervalId = new ContextualizedActivityIntervalId("cor03-remote-idle"),
            State = MachineState.Idle, StartsAtUtc = remoteRunning.EndsAtUtc,
            EndsAtUtc = occurrence.StartsAtUtc.AddSeconds(20000)
        };
        var remoteStream = MetricInputStreamId.ForMachine(remoteMachine);
        var remoteInputs = new List<PositionedMetricInputFact>();
        foreach (var fact in DurableMetricInputFactDeriver.Derive([remoteRunning, remoteIdle], [remoteQuantity]))
            remoteInputs.Add(await inputStore.AppendAsync(new DurableMetricInputAppend(remoteStream,
                fact with { ShiftScheduleAssignmentId = occurrence.ShiftScheduleAssignmentId }, occurrence, day),
                CancellationToken.None));
        var remoteProcessor = new MetricAggregationProcessorId("COR03-other-machine");
        var remoteCheckpoint = new MetricAggregationCheckpoint(remoteProcessor, remoteStream, remoteInputs[^1].Position);
        await aggregateStore.CommitAsync(new MetricAggregationCommit(remoteProcessor, null, remoteCheckpoint, remoteInputs),
            CancellationToken.None);
        var remoteStandardCut = await standards.ReadCurrentCutAsync();
        await standards.PublishAsync(new ProductionStandardVersion
        {
            VersionId = "cor03-other-machine-standard", SourceReference = "approved-remote-standard",
            CompanyId = quantity.CompanyId, SiteId = day.SiteId, MachineId = remoteMachine,
            PartId = new PartId("OTHER-PART"), OperationId = new OperationId("OP"),
            SecondsPerUnit = 30m, EffectiveFromUtc = occurrence.StartsAtUtc,
            EffectiveToUtc = occurrence.EndsAtUtc, PublishedRevision = remoteStandardCut.Revision + 1
        });
        var remoteTransition = await new SqlServerProductionReferenceTimeConvergenceCoordinator(database.ConnectionString)
            .ConvergeAsync(remoteCheckpoint, remoteMachine, null);
        Assert.True(remoteTransition.IsCompleted);
        var remotePair = new ProductionReferenceTimePublicationCut(remoteCheckpoint,
            remoteTransition.CompletedReferenceTimeRevision ?? throw new InvalidDataException("Missing remote reference cut."));
        var remoteSource = new ProductionDayShiftReportingSource(await PublishOriginalAsync(remoteCheckpoint), day);
        var remoteSelection = new SupervisorReplacementReportingSelection(remoteSource, remotePair, remoteRoster.Revision);

        var wider = new SqlServerSupervisorReplacementReportingQualificationReader(database.ConnectionString);
        await Assert.ThrowsAsync<ArgumentException>(() => wider.ReadAsync(prepare.PreparationId, selectedCorrection,
            [selected, selected]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => wider.ReadAsync(prepare.PreparationId, selectedCorrection,
            [selected, remoteSelection with { Cut = new ProductionReferenceTimePublicationCut(remoteCheckpoint,
                ProductionReferenceTimeAuthorityRevision.Empty) }]));
        var widerResult = await wider.ReadAsync(prepare.PreparationId, selectedCorrection, [selected, remoteSelection]);
        Assert.Equal(3, widerResult.Selected.Occurrences);
        Assert.Single(widerResult.Occurrences, item => item.IsReplacement);
        Assert.Equal(new AggregateOeeOperands(45000, 68000, 34000, 720, 800), widerResult.Selected.Original);
        Assert.Equal(new AggregateOeeOperands(45000, 68000, 30600, 730, 780), widerResult.Selected.Prospective);
        Assert.Equal(widerResult.Selected, Assert.Single(widerResult.SiteDays).Totals);
        Assert.Equal(widerResult.Selected, Assert.Single(widerResult.HistoricalSites).Totals);
        var correctedLine = Assert.Single(widerResult.HistoricalLines, item => item.Line == line);
        Assert.Equal(oee.Day.OriginalOee, correctedLine.Totals.OriginalOee);
        Assert.Equal(oee.Day.ProspectiveOee, correctedLine.Totals.ProspectiveOee);
        var remoteReport = Assert.Single(widerResult.HistoricalLines, item => item.Line == remoteLine);
        Assert.Equal(new AggregateOeeOperands(10000, 20000, 6000, 180, 200), remoteReport.Totals.Original);
        Assert.Equal(remoteReport.Totals.Original, remoteReport.Totals.Prospective);
        Assert.Equal(remoteReport.Totals.OriginalOee, remoteReport.Totals.ProspectiveOee);

        // The standard reporting reader must still return only the original results.
        var reportReader = new OperationalMetricReportReader(new SqlServerOperationalMetricProjectionQueryReader(database.ConnectionString));
        var standardReporting = new ProductionLineOeeReader(
            new ProductionDayShiftOperationalMetricReader(new SqlServerMachineShiftOccurrenceRosterStore(database.ConnectionString), reportReader),
            new AggregateOeeEvidenceReader(reportReader));
        var reportQuery = new ProductionDayShiftOperationalMetricQuery([selectedCorrection, remoteSource],
            OperationalMetricEvaluationContextKey.Unpartitioned);
        var originalSelected = await standardReporting.ReadHistoricalSelectedAsync(reportQuery, CancellationToken.None);
        Assert.NotNull(originalSelected);
        Assert.Equal(widerResult.Selected.OriginalOee, originalSelected.Metrics);

        // Explicitly empty next-day rosters extend historical date coverage without
        // adding zero-valued synthetic occurrences or changing the weighted result.
        var nextDay = new ProductionDayId(day.SiteId, day.BusinessDate.AddDays(1));
        var nextOccurrence = new ShiftOccurrenceId(day.SiteId, occurrence.ShiftScheduleAssignmentId,
            occurrence.ShiftId, occurrence.StartsAtUtc.AddDays(1), occurrence.EndsAtUtc.AddDays(1));
        var emptyRoster = new MachineShiftOccurrenceRoster(new MachineId(machine), line, nextDay,
            new MachineShiftOccurrenceRosterRevision(1), []);
        var remoteEmpty = new MachineShiftOccurrenceRoster(remoteMachine, remoteLine, nextDay,
            new MachineShiftOccurrenceRosterRevision(1), []);
        var originalEmptySelection = new SupervisorReplacementReportingSelection(
            new ProductionDayShiftReportingSource(reportingSource, nextDay), exactPair, emptyRoster.Revision);
        var remoteEmptySelection = new SupervisorReplacementReportingSelection(
            new ProductionDayShiftReportingSource(remoteSource.Source, nextDay), remotePair, remoteEmpty.Revision);
        var rosterWriter = new SqlServerMachineShiftOccurrenceRosterStore(database.ConnectionString);
        await rosterWriter.CommitAsync(new MachineShiftOccurrenceRosterCommit(null, emptyRoster), CancellationToken.None);
        await Assert.ThrowsAsync<ArgumentException>(() => wider.ReadAsync(prepare.PreparationId, selectedCorrection,
            [selected, remoteSelection, originalEmptySelection]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => wider.ReadAsync(prepare.PreparationId, selectedCorrection,
            [selected, remoteSelection, originalEmptySelection, remoteEmptySelection]));
        await rosterWriter.CommitAsync(new MachineShiftOccurrenceRosterCommit(null, remoteEmpty), CancellationToken.None);
        var withEmpty = await wider.ReadAsync(prepare.PreparationId, selectedCorrection,
            [selected, remoteSelection, originalEmptySelection, remoteEmptySelection]);
        Assert.Equal(widerResult.Selected, withEmpty.Selected);
        Assert.Equal(2, withEmpty.UnscheduledDays.Count);
        Assert.Equal(3, withEmpty.Occurrences.Count);
        var emptySite = Assert.Single(withEmpty.SiteDays, item => item.From == nextDay.BusinessDate);
        Assert.Equal(0, emptySite.Totals.Occurrences);
        Assert.Equal(new AggregateOeeResult(null, null, null, null), emptySite.Totals.OriginalOee);
        Assert.Equal(emptySite.Totals.OriginalOee, emptySite.Totals.ProspectiveOee);
        Assert.Equal(nextDay.BusinessDate, Assert.Single(withEmpty.HistoricalSites).Through);
        Assert.All(withEmpty.HistoricalLines, item => Assert.Equal(nextDay.BusinessDate, item.Through));

        // Advance only the remote machine with real next-day quantity and duration
        // contributions. Its old empty roster must not hide the new publication,
        // even if the caller tries to use the earlier completed reference-time pair.
        var nextRemoteQuantity = remoteQuantity with
        {
            Id = new ProductionQuantityEvidenceId("cor03-remote-next-day"),
            OccurredAtUtc = nextOccurrence.EndsAtUtc.AddTicks(-1),
            PartCountIncrement = 300, GoodQuantity = 270, RejectedQuantity = 30
        };
        var nextRunning = remoteRunning with
        {
            Id = new ProductionTimeEligibilityIntervalId("cor03-remote-next-running"),
            SourceContextualizedActivityIntervalId = new ContextualizedActivityIntervalId("cor03-remote-next-running"),
            StartsAtUtc = remoteRunning.StartsAtUtc.AddDays(1), EndsAtUtc = remoteRunning.EndsAtUtc.AddDays(1)
        };
        var nextIdle = remoteIdle with
        {
            Id = new ProductionTimeEligibilityIntervalId("cor03-remote-next-idle"),
            SourceContextualizedActivityIntervalId = new ContextualizedActivityIntervalId("cor03-remote-next-idle"),
            StartsAtUtc = remoteIdle.StartsAtUtc.AddDays(1), EndsAtUtc = remoteIdle.EndsAtUtc.AddDays(1)
        };
        var nextInputs = new List<PositionedMetricInputFact>();
        foreach (var fact in DurableMetricInputFactDeriver.Derive([nextRunning, nextIdle], [nextRemoteQuantity]))
            nextInputs.Add(await inputStore.AppendAsync(new DurableMetricInputAppend(remoteStream,
                fact with { ShiftScheduleAssignmentId = nextOccurrence.ShiftScheduleAssignmentId }, nextOccurrence, nextDay),
                CancellationToken.None));
        var nextCheckpoint = new MetricAggregationCheckpoint(remoteProcessor, remoteStream, nextInputs[^1].Position);
        await aggregateStore.CommitAsync(new MetricAggregationCommit(remoteProcessor, remoteCheckpoint, nextCheckpoint, nextInputs),
            CancellationToken.None);
        var nextStandardCut = await standards.ReadCurrentCutAsync();
        await standards.PublishAsync(new ProductionStandardVersion
        {
            VersionId = "cor03-remote-next-standard", SourceReference = "approved-next-standard",
            CompanyId = quantity.CompanyId, SiteId = day.SiteId, MachineId = remoteMachine,
            PartId = new PartId("OTHER-PART"), OperationId = new OperationId("OP"),
            SecondsPerUnit = 30m, EffectiveFromUtc = nextOccurrence.StartsAtUtc,
            EffectiveToUtc = nextOccurrence.EndsAtUtc, PublishedRevision = nextStandardCut.Revision + 1
        });
        var nextTransition = await new SqlServerProductionReferenceTimeConvergenceCoordinator(database.ConnectionString)
            .ConvergeAsync(nextCheckpoint, remoteMachine, remoteCheckpoint.Position);
        Assert.True(nextTransition.IsCompleted);
        var nextPair = new ProductionReferenceTimePublicationCut(nextCheckpoint,
            nextTransition.CompletedReferenceTimeRevision ?? throw new InvalidDataException("Missing next-day reference cut."));
        Assert.Equal(remoteSource.Source, await PublishOriginalAsync(nextCheckpoint));
        await Assert.ThrowsAsync<InvalidOperationException>(() => wider.ReadAsync(prepare.PreparationId, selectedCorrection,
            [selected, remoteSelection, originalEmptySelection, remoteEmptySelection]));
        var nextRemoteSelection = remoteEmptySelection with { Cut = nextPair };
        await Assert.ThrowsAsync<InvalidOperationException>(() => wider.ReadAsync(prepare.PreparationId, selectedCorrection,
            [selected, remoteSelection, originalEmptySelection, nextRemoteSelection]));

        // Correct the remote roster, not the original corrected machine. The
        // second day now contributes 300 unchanged pieces, while the original
        // correction still replaces exactly one occurrence at its historical pair.
        var nextRoster = new MachineShiftOccurrenceRoster(remoteMachine, remoteLine, nextDay,
            new MachineShiftOccurrenceRosterRevision(2),
            [new MachineShiftOccurrenceOwnership(remoteMachine, remoteLine, nextOccurrence, nextDay)]);
        await rosterWriter.CommitAsync(new MachineShiftOccurrenceRosterCommit(remoteEmpty.Revision, nextRoster), CancellationToken.None);
        nextRemoteSelection = nextRemoteSelection with { RosterRevision = nextRoster.Revision };
        var multiDay = await wider.ReadAsync(prepare.PreparationId, selectedCorrection,
            [selected, remoteSelection, originalEmptySelection, nextRemoteSelection]);
        Assert.Single(multiDay.UnscheduledDays);
        Assert.Equal(4, multiDay.Selected.Occurrences);
        Assert.Single(multiDay.Occurrences, item => item.IsReplacement);
        Assert.Equal(new AggregateOeeOperands(55000, 88000, 43000, 990, 1100), multiDay.Selected.Original);
        Assert.Equal(new AggregateOeeOperands(55000, 88000, 39600, 1000, 1080), multiDay.Selected.Prospective);
        var nextSite = Assert.Single(multiDay.SiteDays, item => item.From == nextDay.BusinessDate);
        Assert.Equal(300m, nextSite.Totals.Original.TotalQuantity);
        Assert.Equal(nextSite.Totals.Original, nextSite.Totals.Prospective);
        Assert.Equal(nextSite.Totals.OriginalOee, nextSite.Totals.ProspectiveOee);
        var multiQuery = new ProductionDayShiftOperationalMetricQuery(
            [selectedCorrection, remoteSource, originalEmptySelection.Source, nextRemoteSelection.Source],
            OperationalMetricEvaluationContextKey.Unpartitioned);
        var normalMultiDay = await standardReporting.ReadHistoricalSelectedAsync(multiQuery, CancellationToken.None);
        Assert.NotNull(normalMultiDay);
        Assert.Equal(multiDay.Selected.OriginalOee, normalMultiDay.Metrics);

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
        var nextPreparation = prepare with { PreparationId = Guid.NewGuid(), CandidateId = winner.CandidateId,
            ExpectedPreviousPreparationId = prepare.PreparationId };
        Assert.Equal(51158, (await Assert.ThrowsAsync<SqlException>(() =>
            preparations.PrepareAsync(nextPreparation with { ExpectedPreviousPreparationId = null }))).Number);
        Assert.Null(await preparations.ReadAsync(nextPreparation.PreparationId));
        // Two reviewers preparing the same current candidate cannot create two heads.
        var competingPreparation = nextPreparation with { PreparationId = Guid.NewGuid() };
        async Task<bool> TryPrepareAsync(SupervisorReplacementPreparationRequest item)
        {
            try { return await preparations.PrepareAsync(item); }
            catch (SqlException error) when (error.Number is 51157 or 51158) { return false; }
        }
        var preparedResults = await Task.WhenAll(TryPrepareAsync(nextPreparation), TryPrepareAsync(competingPreparation));
        Assert.Single(preparedResults, value => value);
        var acceptedPreparation = preparedResults[0] ? nextPreparation : competingPreparation;
        var rejectedPreparation = preparedResults[0] ? competingPreparation : nextPreparation;
        Assert.Null(await preparations.ReadAsync(rejectedPreparation.PreparationId));
        var preparedLater = await preparations.ReadAsync(acceptedPreparation.PreparationId);
        Assert.NotNull(preparedLater);
        Assert.Equal(2, preparedLater.RevisionNumber);
        Assert.Equal(later, preparedLater.Preview);
        Assert.False(await preparations.PrepareAsync(prepare));
        Assert.Equal(prepared, await preparations.ReadAsync(prepare.PreparationId));
        Assert.False(await preparations.PrepareAsync(acceptedPreparation));
        // Exact historical preparation replay remains separate from the newer candidate.
        var oldPair = await new SqlServerSupervisorReplacementPairedCutReader(database.ConnectionString)
            .ReadAsync(prepare.PreparationId, exactPair);
        var newPair = await paired.ReadAsync(acceptedPreparation.PreparationId, exactPair);
        Assert.Equal(pairedPreview.ProspectiveDay, oldPair.ProspectiveDay);
        var historicalOee = await new SqlServerSupervisorReplacementOeeQualificationReader(database.ConnectionString)
            .ReadAsync(prepare.PreparationId, exactPair, roster.Revision);
        Assert.Equal(oee.Shift, historicalOee.Shift);
        Assert.Equal(oee.Day, historicalOee.Day);

        Assert.Equal(request.CandidateId, Assert.Single(oldPair.ProspectiveDayMembers,
            item => item.Occurrence == occurrence).ReplacementCandidateId);
        Assert.Equal(winner.CandidateId, Assert.Single(newPair.ProspectiveDayMembers,
            item => item.Occurrence == occurrence).ReplacementCandidateId);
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
        var dayAggregate = await aggregateStore.ReadProductionDayAggregateAsync(processor,
            new ProductionDayMetricAggregateKey(new MachineId(machine), day, MetricInputFactKeys.PartCountIncrement),
            CancellationToken.None);
        Assert.NotNull(dayAggregate);
        Assert.Equal(600m, dayAggregate.Value);
        var preservedReference = await new SqlServerCompletedShiftIdealTimeReader(database.ConnectionString)
            .ReadAtReferenceTimeCutAsync(checkpoint, new MachineId(machine), occurrence);
        Assert.NotNull(preservedReference);
        Assert.Equal(exactPair, preservedReference.Cut);
        Assert.Equal(25000m, preservedReference.Completion.IdealProductionSeconds);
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
            SELECT COUNT_BIG(*) FROM dbo.SupervisorReplacementPreparation WHERE OriginalPublicationId = @root;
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
        Assert.True(await rows.NextResultAsync());
        Assert.True(await rows.ReadAsync());
        Assert.Equal(2L, rows.GetInt64(0));
        await rows.DisposeAsync();

        // Evidence may retain a precise but currently unrepresentable candidate;
        // preparation must reject it atomically without overwriting its predecessor.
        var candidateHead = winner.CandidateId;
        var preparationHead = acceptedPreparation.PreparationId;
        foreach (var cycle in new[] { 0.0000001m, 99999999999999m })
        {
            var invalid = request with { CandidateId = Guid.NewGuid(), ExpectedPredecessorId = candidateHead,
                IdealCycleSeconds = cycle, Reason = "Unrepresentable reference-time candidate" };
            Assert.True(await store.AppendAsync(invalid));
            Assert.False(await store.AppendAsync(invalid));
            candidateHead = invalid.CandidateId;
            var invalidPreparation = prepare with { PreparationId = Guid.NewGuid(), CandidateId = candidateHead,
                ExpectedPreviousPreparationId = preparationHead };
            await Assert.ThrowsAsync<InvalidOperationException>(() => preparations.PrepareAsync(invalidPreparation));
            Assert.Null(await preparations.ReadAsync(invalidPreparation.PreparationId));
        }

        // All cases replace the original, never the previous candidate's quantity.
        // Each is a durable new candidate and independently reviewed preparation.
        var cases = new[]
        {
            (Good: 520, Rejected: 30, Cycle: 40m, Ideal: 22000m), // increase
            (Good: 480, Rejected: 20, Cycle: 50m, Ideal: 25000m), // quality only
            (Good: 450, Rejected: 50, Cycle: 40m, Ideal: 20000m), // cycle only
            (Good: 0, Rejected: 0, Cycle: 45m, Ideal: 0m), // scheduled zero production
            (Good: 0, Rejected: 500, Cycle: 50m, Ideal: 25000m), // all rejected
            (Good: 460, Rejected: 20, Cycle: 45.125001m, Ideal: 21660.000480m) // exact fractional standard
        };
        foreach (var item in cases)
        {
            var candidate = request with { CandidateId = Guid.NewGuid(), ExpectedPredecessorId = candidateHead,
                GoodQuantity = item.Good, RejectedQuantity = item.Rejected, IdealCycleSeconds = item.Cycle };
            Assert.True(await store.AppendAsync(candidate));
            Assert.False(await store.AppendAsync(candidate));
            var review = prepare with { PreparationId = Guid.NewGuid(), CandidateId = candidate.CandidateId,
                ExpectedPreviousPreparationId = preparationHead };
            Assert.True(await preparations.PrepareAsync(review));
            Assert.False(await preparations.PrepareAsync(review));
            candidateHead = candidate.CandidateId;
            preparationHead = review.PreparationId;

            var total = item.Good + item.Rejected;
            var membership = await paired.ReadAsync(review.PreparationId, exactPair);
            Assert.Equal(new SupervisorReplacementCutTotals(450, 50, 25000m), membership.OriginalShift);
            Assert.Equal(new SupervisorReplacementCutTotals(item.Good, item.Rejected, item.Ideal), membership.ProspectiveShift);
            Assert.Equal(2, membership.ProspectiveDayMembers.Count);
            var member = Assert.Single(membership.ProspectiveDayMembers, row => row.Occurrence == occurrence);
            Assert.Equal(quantity.Id, member.OriginalSourceId);
            Assert.Equal(candidate.CandidateId, member.ReplacementCandidateId);

            var qualified = await wider.ReadAsync(review.PreparationId, selectedCorrection,
                [selected, remoteSelection, originalEmptySelection, nextRemoteSelection]);
            Assert.Equal(multiDay.Selected.Original, qualified.Selected.Original);
            Assert.Equal(4, qualified.Selected.Occurrences);
            Assert.Single(qualified.UnscheduledDays);
            var correctedRow = Assert.Single(qualified.Occurrences, row => row.IsReplacement);
            var operands = new AggregateOeeOperands(25000, 28000, item.Ideal, item.Good, total);
            Assert.Equal(operands, correctedRow.Prospective);
            Assert.Equal(new AggregateOeeOperands(55000, 88000, 18000m + item.Ideal, 540 + item.Good, 600 + total),
                qualified.Selected.Prospective);
            Assert.All(qualified.Occurrences.Where(row => !row.IsReplacement),
                row => Assert.Equal(row.Original, row.Prospective));
            var shiftResult = AggregateOeeCalculator.Calculate([correctedRow.Prospective]);
            if (total == 0)
            {
                Assert.Equal(0m, shiftResult.Performance);
                Assert.Null(shiftResult.Quality);
                Assert.Null(shiftResult.Oee);
                Assert.NotNull(qualified.Selected.ProspectiveOee.Oee);
            }
            else if (item.Good == 0)
            {
                Assert.Equal(0m, shiftResult.Quality);
                Assert.Equal(0m, shiftResult.Oee);
            }
        }

        // Recompose the stores to prove the durable current head is distinct
        // from historical receipts; old valid preparations remain replayable.
        preparations = new SqlServerSupervisorReplacementPreparationStore(database.ConnectionString);
        wider = new SqlServerSupervisorReplacementReportingQualificationReader(database.ConnectionString);
        var currentReceipt = await preparations.ReadCurrentAsync(preparationHead);
        Assert.NotNull(currentReceipt);
        Assert.Equal(candidateHead, currentReceipt.Request.CandidateId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => preparations.ReadCurrentAsync(prepare.PreparationId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => wider.ReadCurrentAsync(prepare.PreparationId,
            selectedCorrection, [selected, remoteSelection, originalEmptySelection, nextRemoteSelection]));
        var currentQualified = await wider.ReadCurrentAsync(preparationHead, selectedCorrection,
            [selected, remoteSelection, originalEmptySelection, nextRemoteSelection]);
        Assert.Equal(1080m, currentQualified.Selected.Prospective.TotalQuantity);

        // Current authority is distinct from historical audit provenance.
        async Task SetReviewerActiveAsync(bool active)
        {
            await using var update = new SqlCommand("UPDATE dbo.LocalUser SET IsActive = @active WHERE UserId = @id;", connection);
            update.Parameters.Add("@active", SqlDbType.Bit).Value = active;
            update.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = reviewer;
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
        }
        await SetReviewerActiveAsync(false);
        Assert.Equal(currentReceipt, await preparations.ReadAsync(preparationHead));
        await Assert.ThrowsAsync<InvalidOperationException>(() => preparations.ReadCurrentAsync(preparationHead));
        await SetReviewerActiveAsync(true);
        Assert.Equal(currentReceipt, await preparations.ReadCurrentAsync(preparationHead));

        // Simulate retained-state corruption on this disposable SQL database.
        // A corrupt historical operand must block both historical and current
        // qualification, and prevent a new preparation from committing.
        async Task SetHistoricalGoodAsync(int good)
        {
            await using var update = new SqlCommand(
                "UPDATE dbo.SupervisorReplacementPreparation SET ReplacementGood = @good WHERE PreparationId = @id;", connection);
            update.Parameters.Add("@good", SqlDbType.BigInt).Value = good;
            update.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = prepare.PreparationId;
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
        }
        await SetHistoricalGoodAsync(461);
        await Assert.ThrowsAsync<InvalidDataException>(() => preparations.ReadAsync(prepare.PreparationId));
        await Assert.ThrowsAsync<InvalidDataException>(() => paired.ReadAsync(prepare.PreparationId, exactPair));
        await Assert.ThrowsAsync<InvalidDataException>(() => preparations.ReadCurrentAsync(preparationHead));
        await Assert.ThrowsAsync<InvalidDataException>(() => preparations.PrepareAsync(prepare));

        var recoveryCandidate = request with { CandidateId = Guid.NewGuid(), ExpectedPredecessorId = candidateHead };
        Assert.True(await store.AppendAsync(recoveryCandidate));
        var recoveryPreparation = prepare with { PreparationId = Guid.NewGuid(), CandidateId = recoveryCandidate.CandidateId,
            ExpectedPreviousPreparationId = preparationHead };
        await Assert.ThrowsAsync<InvalidDataException>(() => preparations.PrepareAsync(recoveryPreparation));
        Assert.Null(await preparations.ReadAsync(recoveryPreparation.PreparationId));
        await SetHistoricalGoodAsync(460);
        await Assert.ThrowsAsync<InvalidOperationException>(() => preparations.ReadCurrentAsync(preparationHead));
        Assert.Equal(currentReceipt, await preparations.ReadAsync(preparationHead));
        Assert.True(await preparations.PrepareAsync(recoveryPreparation));
        Assert.False(await preparations.PrepareAsync(recoveryPreparation));
        var recovered = await wider.ReadCurrentAsync(recoveryPreparation.PreparationId, selectedCorrection,
            [selected, remoteSelection, originalEmptySelection, nextRemoteSelection]);
        Assert.Equal(multiDay.Selected, recovered.Selected);

        var oldQualified = await wider.ReadAsync(prepare.PreparationId, selectedCorrection,
            [selected, remoteSelection, originalEmptySelection, nextRemoteSelection]);
        Assert.Equal(multiDay.Selected, oldQualified.Selected);
        var finalPublished = await standardReporting.ReadHistoricalSelectedAsync(multiQuery, CancellationToken.None);
        Assert.NotNull(finalPublished);
        Assert.Equal(normalMultiDay.Metrics, finalPublished.Metrics);
        Assert.Equal(original, Assert.Single(await reader.ReadAsync(new MachineId(machine), null, 10)));
        Assert.Empty(await reader.ReadAsync(new MachineId(machine), original.Position, 10));
    }
}
