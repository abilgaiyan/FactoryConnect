using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerSupervisorQualificationWriterTests
{
    [Theory]
    [InlineData("MachineId")]
    [InlineData("ShiftScheduleAssignmentId")]
    [InlineData("ShiftId")]
    [InlineData("ShiftStartsAtUtc")]
    [InlineData("ShiftEndsAtUtc")]
    [InlineData("ProductionOrder")]
    [InlineData("PartNumber")]
    [InlineData("Operation")]
    public async Task AuthoritativeSourceRejectsCorruptedReceiptScope(string field)
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var completion = Guid.NewGuid();
        await using (var setup = new SqlCommand("""
            DECLARE @entry uniqueidentifier = NEWID(), @machine uniqueidentifier = NEWID(), @decision uniqueidentifier = NEWID();
            INSERT dbo.SupervisorProductionEntry
                (EntryId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                 ShiftEndsAtUtc, ProductionOrder, PartNumber, Operation, EnteredBy, RecordedAtUtc,
                 GoodQuantity, RejectedQuantity)
            VALUES (@entry, @machine, N'assignment', N'shift', '2026-01-01T00:00:00+00:00',
                    '2026-01-01T08:00:00+00:00', N'WO', N'PART', N'OP', N'operator',
                    '2026-01-01T08:01:00+00:00', 10, 2);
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
            VALUES (@completion, @entry, @entry, @decision, 10, 2, 50);
            IF @reopened = 1
                INSERT dbo.SupervisorShiftCompletion
                    (CompletionRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                     ShiftEndsAtUtc, RevisionNumber, IsCompleted, RecordedBy, RecordedAtUtc, Reason)
                VALUES (NEWID(), @machine, N'assignment', N'shift', '2026-01-01T00:00:00+00:00',
                        '2026-01-01T08:00:00+00:00', 2, 0, N'operator', '2026-01-01T08:05:00+00:00', N'Correction');
            """, connection))
        {
            setup.Parameters.Add("@completion", System.Data.SqlDbType.UniqueIdentifier).Value = completion;
            setup.Parameters.Add("@reopened", System.Data.SqlDbType.Bit).Value = false;
            await setup.ExecuteNonQueryAsync();
        }

        Assert.True(await new SqlServerSupervisorAuthoritativePublicationWriter(database.ConnectionString)
            .PublishAsync(completion));
        await using var machineQuery = new SqlCommand(
            "SELECT MachineId FROM dbo.SupervisorShiftCompletion WHERE CompletionRevisionId = @id", connection);
        machineQuery.Parameters.Add("@id", System.Data.SqlDbType.UniqueIdentifier).Value = completion;
        var machine = new FactoryConnect.Abstractions.MachineId((Guid)(await machineQuery.ExecuteScalarAsync())!);
        var reader = new SqlServerSupervisorPublicationSourceReader(database.ConnectionString);
        var valid = Assert.Single(await reader.ReadAsync(machine, null, 10));
        Assert.Equal(completion, valid.PublicationId);
        Assert.Equal(10, valid.GoodQuantity);
        Assert.Equal(2, valid.RejectedQuantity);
        var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var frozenReader = new SqlServerCompletedShiftIdealTimeReader(database.ConnectionString);
        var frozen = await frozenReader.ReadAsync(completion);
        Assert.NotNull(frozen);
        Assert.Equal(600m, frozen.IdealProductionSeconds);
        Assert.Equal(frozen, await frozenReader.ReadForShiftAsync(machine.Value, "assignment", "shift", from, from.AddHours(8)));
        var statement = field switch
        {
            "MachineId" => "UPDATE dbo.SupervisorProductionQualificationReceipt SET MachineId = NEWID() WHERE ReceiptId = @id",
            "ShiftScheduleAssignmentId" => "UPDATE dbo.SupervisorProductionQualificationReceipt SET ShiftScheduleAssignmentId = N'other' WHERE ReceiptId = @id",
            "ShiftId" => "UPDATE dbo.SupervisorProductionQualificationReceipt SET ShiftId = N'other' WHERE ReceiptId = @id",
            "ShiftStartsAtUtc" => "UPDATE dbo.SupervisorProductionQualificationReceipt SET ShiftStartsAtUtc = DATEADD(minute, 1, ShiftStartsAtUtc) WHERE ReceiptId = @id",
            "ShiftEndsAtUtc" => "UPDATE dbo.SupervisorProductionQualificationReceipt SET ShiftEndsAtUtc = DATEADD(minute, 1, ShiftEndsAtUtc) WHERE ReceiptId = @id",
            "ProductionOrder" => "UPDATE dbo.SupervisorProductionQualificationReceipt SET ProductionOrder = N'other' WHERE ReceiptId = @id",
            "PartNumber" => "UPDATE dbo.SupervisorProductionQualificationReceipt SET PartNumber = N'other' WHERE ReceiptId = @id",
            "Operation" => "UPDATE dbo.SupervisorProductionQualificationReceipt SET Operation = N'other' WHERE ReceiptId = @id",
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        await using var corrupt = new SqlCommand(statement, connection);
        corrupt.Parameters.Add("@id", System.Data.SqlDbType.UniqueIdentifier).Value = completion;
        Assert.Equal(1, await corrupt.ExecuteNonQueryAsync());
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(machine, null, 10));
        Assert.Equal("Supervisor publication has no valid frozen completion.", error.Message);
        Assert.Null(await frozenReader.ReadAsync(completion));
        Assert.Null(await frozenReader.ReadForShiftAsync(machine.Value, "assignment", "shift", from, from.AddHours(8)));
    }

    [Theory]
    [InlineData("Approved", false, true, false)]
    [InlineData("Approved", false, true, true)]
    [InlineData("Rejected", false, false, false)]
    [InlineData("Approved", true, false, false)]
    [InlineData("Missing", false, false, false)]
    public async Task OnlyCurrentApprovedRevisionQualifies(string decision, bool superseded, bool expected, bool supersedeAfterVerification)
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var machine = Guid.NewGuid();
        var entry = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var receipt = Guid.NewGuid();
        await using (var setup = new SqlCommand("""
            INSERT dbo.SupervisorProductionEntry
                (EntryId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                 ShiftEndsAtUtc, ProductionOrder, PartNumber, Operation, EnteredBy, RecordedAtUtc)
            VALUES (@entry, @machine, N'assignment', N'shift', '2026-01-01T00:00:00+00:00',
                    '2026-01-01T08:00:00+00:00', N'WO', N'PART', N'OP', N'operator',
                    '2026-01-01T08:01:00+00:00');
            INSERT dbo.SupervisorProductionEntryRevision
                (RevisionId, EntryId, RevisionNumber, ProductionOrder, PartNumber, Operation,
                 GoodQuantity, RejectedQuantity, CorrectionReason, RevisedBy, RevisedAtUtc)
            VALUES (@revision, @entry, 1, N'WO', N'PART', N'OP', 10, 2, N'Correction',
                    N'operator', '2026-01-01T08:02:00+00:00');
            IF @decision <> N'Missing'
                INSERT dbo.SupervisorProductionEntryRevisionReview
                    (RevisionId, DecisionId, Decision, Reason, ReviewedBy, ReviewedAtUtc)
                VALUES (@revision, NEWID(), @decision, N'Review', N'reviewer',
                        '2026-01-01T08:03:00+00:00');
            IF @superseded = 1
                INSERT dbo.SupervisorProductionEntryRevision
                    (RevisionId, EntryId, PreviousRevisionId, RevisionNumber, ProductionOrder,
                     PartNumber, Operation, GoodQuantity, RejectedQuantity, CorrectionReason,
                     RevisedBy, RevisedAtUtc)
                VALUES (NEWID(), @entry, @revision, 2, N'WO', N'PART', N'OP', 11, 2,
                        N'Correction', N'operator', '2026-01-01T08:04:00+00:00');
            """, connection))
        {
            setup.Parameters.Add("@machine", System.Data.SqlDbType.UniqueIdentifier).Value = machine;
            setup.Parameters.Add("@entry", System.Data.SqlDbType.UniqueIdentifier).Value = entry;
            setup.Parameters.Add("@revision", System.Data.SqlDbType.UniqueIdentifier).Value = revision;
            setup.Parameters.Add("@decision", System.Data.SqlDbType.NVarChar, 20).Value = decision;
            setup.Parameters.Add("@superseded", System.Data.SqlDbType.Bit).Value = superseded;
            await setup.ExecuteNonQueryAsync();
        }
        var writer = new SqlServerSupervisorQualificationWriter(database.ConnectionString);
        Assert.False(await writer.QualifyAsync(Guid.NewGuid(), revision, Guid.NewGuid(), "population", "test-authority"));
        Assert.False(await writer.QualifyAsync(entry, revision, Guid.NewGuid(), "population", "test-authority",
            Guid.NewGuid(), "test-authority"));
        Assert.False(await writer.QualifyAsync(entry, revision, Guid.NewGuid(), "population", "operator",
            machine, "operator"));
        Assert.False(await writer.QualifyAsync(entry, revision, Guid.NewGuid(), "population", "reviewer",
            machine, "reviewer"));
        Assert.Equal(expected, await writer.QualifyAsync(entry, revision, receipt, "population", "test-authority",
            machine, "test-authority"));
        Assert.False(await writer.QualifyAsync(entry, revision, Guid.NewGuid(), "population", "test-authority"));
        await using var verify = new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.SupervisorProductionQualificationReceipt
            WHERE ReceiptId = @receipt AND EvidenceId = @revision AND ProducedQuantity = 12
              AND GoodQuantity = 10 AND RejectedQuantity = 2 AND PartNumber = N'PART'
              AND PopulationKey = N'population' AND AuthorityReference = N'test-authority'
            """, connection);
        verify.Parameters.Add("@receipt", System.Data.SqlDbType.UniqueIdentifier).Value = receipt;
        verify.Parameters.Add("@revision", System.Data.SqlDbType.UniqueIdentifier).Value = revision;
        Assert.Equal(expected ? 1L : 0L, (long)(await verify.ExecuteScalarAsync())!);
        var verifier = new SqlServerSupervisorVerificationWriter(database.ConnectionString);
        var verification = Guid.NewGuid();
        Assert.False(await verifier.VerifyAsync(receipt, Guid.NewGuid(), 12, "population", "test-authority"));
        Assert.False(await verifier.VerifyAsync(receipt, Guid.NewGuid(), 13, "population", "independent-authority"));
        Assert.False(await verifier.VerifyAsync(receipt, Guid.NewGuid(), 12, "wrong-population", "independent-authority"));
        Assert.False(await verifier.VerifyAsync(Guid.NewGuid(), Guid.NewGuid(), 12, "population", "independent-authority"));
        Assert.False(await verifier.VerifyAsync(receipt, Guid.NewGuid(), 12, "population", "independent-authority",
            Guid.NewGuid(), "independent-authority"));
        Assert.False(await verifier.VerifyAsync(receipt, Guid.NewGuid(), 12, "population", "operator",
            machine, "operator"));
        Assert.False(await verifier.VerifyAsync(receipt, Guid.NewGuid(), 12, "population", "reviewer",
            machine, "reviewer"));
        Assert.False(await verifier.VerifyAsync(receipt, Guid.NewGuid(), 12, "population", "test-authority",
            machine, "test-authority"));
        Assert.Equal(expected, await verifier.VerifyAsync(receipt, verification, 12, "population", "independent-authority",
            machine, "independent-authority"));
        Assert.False(await verifier.VerifyAsync(receipt, Guid.NewGuid(), 12, "population", "independent-authority"));
        await using (var check = new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.SupervisorAcceptedProductionVerification
            WHERE VerificationId = @verification AND ReceiptId = @receipt
              AND VerifiedProducedQuantity = 12 AND Coverage = N'Complete'
              AND AuthorityReference = N'independent-authority'
            """, connection))
        {
            check.Parameters.Add("@verification", System.Data.SqlDbType.UniqueIdentifier).Value = verification;
            check.Parameters.Add("@receipt", System.Data.SqlDbType.UniqueIdentifier).Value = receipt;
            Assert.Equal(expected ? 1L : 0L, (long)(await check.ExecuteScalarAsync())!);
        }
        if (supersedeAfterVerification)
        {
            await using var correction = new SqlCommand("""
                INSERT dbo.SupervisorProductionEntryRevision
                    (RevisionId, EntryId, PreviousRevisionId, RevisionNumber, ProductionOrder,
                     PartNumber, Operation, GoodQuantity, RejectedQuantity, CorrectionReason,
                     RevisedBy, RevisedAtUtc)
                VALUES (NEWID(), @entry, @revision, 2, N'WO', N'PART', N'OP', 11, 2,
                        N'Correction', N'operator', TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'));
                """, connection);
            correction.Parameters.Add("@entry", System.Data.SqlDbType.UniqueIdentifier).Value = entry;
            correction.Parameters.Add("@revision", System.Data.SqlDbType.UniqueIdentifier).Value = revision;
            await correction.ExecuteNonQueryAsync();
        }
        var publisher = new SqlServerVerifiedSupervisorPublicationWriter(database.ConnectionString);
        var publication = Guid.NewGuid();
        Assert.False(await publisher.PublishAsync(receipt, Guid.NewGuid(), Guid.NewGuid()));
        var publishExpected = expected && !supersedeAfterVerification;
        Assert.False(await publisher.PublishAsync(receipt, verification, Guid.NewGuid(),
            Guid.NewGuid(), "test-authority", "independent-authority"));
        Assert.False(await publisher.PublishAsync(receipt, verification, Guid.NewGuid(),
            machine, "wrong-qualifier", "independent-authority"));
        Assert.False(await publisher.PublishAsync(receipt, verification, Guid.NewGuid(),
            machine, "test-authority", "wrong-verifier"));
        Assert.False(await publisher.PublishAsync(receipt, verification, Guid.NewGuid(),
            machine, "independent-authority", "test-authority"));
        Assert.Equal(publishExpected, await publisher.PublishAsync(receipt, verification, publication,
            machine, "test-authority", "independent-authority"));
        if (publishExpected)
        {
            var quality = await new SqlServerAcceptedShiftQualityReader(database.ConnectionString).ReadAsync(publication);
            Assert.NotNull(quality);
            Assert.Equal(12L, quality.ProducedQuantity);
            Assert.Equal(10L, quality.GoodQuantity);
            Assert.Equal(2L, quality.RejectedQuantity);
            var replay = await Assert.ThrowsAsync<SqlException>(
                () => publisher.PublishAsync(receipt, verification, Guid.NewGuid(),
                    machine, "test-authority", "independent-authority"));
            Assert.Equal(51039, replay.Number);
        }
        await using var count = new SqlCommand("""
            SELECT (SELECT COUNT_BIG(*) FROM dbo.SupervisorProductionQualificationReceipt),
                   (SELECT COUNT_BIG(*) FROM dbo.SupervisorAcceptedShiftProduction),
                   (SELECT COUNT_BIG(*) FROM dbo.SupervisorAcceptedProductionVerification)
            """, connection);
        await using var reader = await count.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(expected ? 1L : 0L, reader.GetInt64(0));
        Assert.Equal(publishExpected ? 1L : 0L, reader.GetInt64(1));
        Assert.Equal(expected ? 1L : 0L, reader.GetInt64(2));
    }

    [Theory]
    [InlineData("Approved", false, true)]
    [InlineData("Rejected", false, false)]
    [InlineData("Missing", false, false)]
    [InlineData("Approved", true, false)]
    public async Task OnlyCurrentApprovedOriginalEntryQualifies(string decision, bool superseded, bool expected)
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var machine = Guid.NewGuid();
        var entry = Guid.NewGuid();
        var receipt = Guid.NewGuid();
        await using (var setup = new SqlCommand("""
            INSERT dbo.SupervisorProductionEntry
                (EntryId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                 ShiftEndsAtUtc, ProductionOrder, PartNumber, Operation, EnteredBy, RecordedAtUtc,
                 GoodQuantity, RejectedQuantity)
            VALUES (@entry, @machine, N'assignment', N'shift', '2026-01-01T00:00:00+00:00',
                    '2026-01-01T08:00:00+00:00', N'WO', N'PART', N'OP', N'operator',
                    '2026-01-01T08:01:00+00:00', 10, 2);
            IF @decision <> N'Missing'
                INSERT dbo.SupervisorProductionEntryReview
                    (EntryId, DecisionId, Decision, Reason, ReviewedBy, ReviewedAtUtc)
                VALUES (@entry, NEWID(), @decision, N'Review', N'reviewer',
                        '2026-01-01T08:03:00+00:00');
            IF @superseded = 1
                INSERT dbo.SupervisorProductionEntryRevision
                    (RevisionId, EntryId, RevisionNumber, ProductionOrder, PartNumber, Operation,
                     GoodQuantity, RejectedQuantity, CorrectionReason, RevisedBy, RevisedAtUtc)
                VALUES (NEWID(), @entry, 1, N'WO', N'PART', N'OP', 11, 2,
                        N'Correction', N'operator', '2026-01-01T08:04:00+00:00');
            """, connection))
        {
            setup.Parameters.Add("@machine", System.Data.SqlDbType.UniqueIdentifier).Value = machine;
            setup.Parameters.Add("@entry", System.Data.SqlDbType.UniqueIdentifier).Value = entry;
            setup.Parameters.Add("@decision", System.Data.SqlDbType.NVarChar, 20).Value = decision;
            setup.Parameters.Add("@superseded", System.Data.SqlDbType.Bit).Value = superseded;
            await setup.ExecuteNonQueryAsync();
        }
        var writer = new SqlServerSupervisorQualificationWriter(database.ConnectionString);
        Assert.False(await writer.QualifyOriginalAsync(entry, Guid.NewGuid(), "population", "authority", Guid.NewGuid(), "qualifier"));
        Assert.False(await writer.QualifyOriginalAsync(entry, Guid.NewGuid(), "population", "authority", machine, "operator"));
        Assert.False(await writer.QualifyOriginalAsync(entry, Guid.NewGuid(), "population", "authority", machine, "reviewer"));
        Assert.Equal(expected, await writer.QualifyOriginalAsync(entry, receipt, "population", "authority", machine, "qualifier"));
        Assert.False(await writer.QualifyOriginalAsync(entry, Guid.NewGuid(), "population", "authority", machine, "qualifier"));
        await using var check = new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.SupervisorProductionQualificationReceipt
            WHERE ReceiptId = @receipt AND EvidenceId = @entry AND EvidenceKind = N'SupervisorEntry'
              AND ProducedQuantity = 12 AND GoodQuantity = 10 AND RejectedQuantity = 2
              AND PartNumber = N'PART' AND PopulationKey = N'population'
            """, connection);
        check.Parameters.Add("@receipt", System.Data.SqlDbType.UniqueIdentifier).Value = receipt;
        check.Parameters.Add("@entry", System.Data.SqlDbType.UniqueIdentifier).Value = entry;
        Assert.Equal(expected ? 1L : 0L, (long)(await check.ExecuteScalarAsync())!);
        var verifier = new SqlServerSupervisorVerificationWriter(database.ConnectionString);
        var verification = Guid.NewGuid();
        Assert.False(await verifier.VerifyOriginalAsync(receipt, Guid.NewGuid(), 13, "population", "verifier", machine, "verifier"));
        Assert.False(await verifier.VerifyOriginalAsync(receipt, Guid.NewGuid(), 12, "wrong-population", "verifier", machine, "verifier"));
        Assert.False(await verifier.VerifyOriginalAsync(receipt, Guid.NewGuid(), 12, "population", "authority", machine, "authority"));
        Assert.False(await verifier.VerifyOriginalAsync(receipt, Guid.NewGuid(), 12, "population", "verifier", machine, "operator"));
        Assert.False(await verifier.VerifyOriginalAsync(receipt, Guid.NewGuid(), 12, "population", "verifier", machine, "reviewer"));
        Assert.Equal(expected, await verifier.VerifyOriginalAsync(receipt, verification, 12, "population", "verifier", machine, "verifier"));
        Assert.False(await verifier.VerifyOriginalAsync(receipt, Guid.NewGuid(), 12, "population", "verifier", machine, "verifier"));
        var publisher = new SqlServerVerifiedSupervisorPublicationWriter(database.ConnectionString);
        var publication = Guid.NewGuid();
        Assert.False(await publisher.PublishAsync(receipt, verification, Guid.NewGuid(), machine, "wrong-authority", "verifier"));
        Assert.Equal(expected, await publisher.PublishAsync(receipt, verification, publication, machine, "authority", "verifier"));
        if (expected)
        {
            var quality = await new SqlServerAcceptedShiftQualityReader(database.ConnectionString).ReadAsync(publication);
            Assert.NotNull(quality);
            Assert.Equal(12L, quality.ProducedQuantity);
            Assert.Equal(10L, quality.GoodQuantity);
            Assert.Equal(2L, quality.RejectedQuantity);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    public async Task CompletedOriginalWorkflowPublishesOnlyCurrentCompletion(bool reopened, bool supervisorAuthoritative, bool reopenDuringRead)
    {
        await using var database = await SqlStartupIsolatedDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        var completion = Guid.NewGuid();
        await using (var setup = new SqlCommand("""
            DECLARE @entry uniqueidentifier = NEWID(), @machine uniqueidentifier = NEWID(), @decision uniqueidentifier = NEWID();
            INSERT dbo.SupervisorProductionEntry
                (EntryId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                 ShiftEndsAtUtc, ProductionOrder, PartNumber, Operation, EnteredBy, RecordedAtUtc,
                 GoodQuantity, RejectedQuantity)
            VALUES (@entry, @machine, N'assignment', N'shift', '2026-01-01T00:00:00+00:00',
                    '2026-01-01T08:00:00+00:00', N'WO', N'PART', N'OP', N'operator',
                    '2026-01-01T08:01:00+00:00', 10, 2);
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
            VALUES (@completion, @entry, @entry, @decision, 10, 2, 50);
            IF @reopened = 1
                INSERT dbo.SupervisorShiftCompletion
                    (CompletionRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                     ShiftEndsAtUtc, RevisionNumber, IsCompleted, RecordedBy, RecordedAtUtc, Reason)
                VALUES (NEWID(), @machine, N'assignment', N'shift', '2026-01-01T00:00:00+00:00',
                        '2026-01-01T08:00:00+00:00', 2, 0, N'operator', '2026-01-01T08:05:00+00:00', N'Correction');
            """, connection))
        {
            setup.Parameters.Add("@completion", System.Data.SqlDbType.UniqueIdentifier).Value = completion;
            setup.Parameters.Add("@reopened", System.Data.SqlDbType.Bit).Value = reopened;
            await setup.ExecuteNonQueryAsync();
        }
        var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var before = from.AddDays(1);
        var discovery = new SqlServerPendingCompletedShiftReader(database.ConnectionString);
        var page = await discovery.ReadAsync(from, before, 1);
        if (reopened) Assert.Empty(page.Items);
        else Assert.Equal(completion, Assert.Single(page.Items).CompletionRevisionId);
        Assert.False(page.HasMore);
        var batch = new SqlServerCompletedShiftBatchProcessor(database.ConnectionString);
        var held = await batch.ProcessAsync(from, before, 1, (_, _) =>
            Task.FromResult<SqlServerCompletedShiftBatchProcessor.VerifiedPopulation?>(null));
        Assert.Equal(reopened ? 0 : 1, held.Held);
        Assert.Equal(0, held.Published);
        if (supervisorAuthoritative)
        {
            var writer = new SqlServerSupervisorAuthoritativePublicationWriter(database.ConnectionString);
            Assert.Equal(!reopened, await writer.PublishAsync(completion));
            Assert.Equal(!reopened, await writer.PublishAsync(completion));
            var accepted = await new SqlServerAcceptedShiftQualityReader(database.ConnectionString).ReadAsync(completion);
            var frozen = await new SqlServerCompletedShiftIdealTimeReader(database.ConnectionString).ReadAsync(completion);
            if (reopened)
            {
                Assert.Null(accepted);
                Assert.Null(frozen);
            }
            else
            {
                Assert.NotNull(accepted);
                Assert.Null(accepted.VerificationId);
                Assert.Equal(12L, accepted.ProducedQuantity);
                Assert.Equal(10L, accepted.GoodQuantity);
                Assert.Equal(2L, accepted.RejectedQuantity);
                Assert.NotNull(frozen);
                Assert.Equal(600m, frozen.IdealProductionSeconds);
                await AssertCanonicalReferenceTimeProofAsync(database.ConnectionString, connection, completion, from, frozen, reopenDuringRead);
                if (reopenDuringRead) return;
                // A receipt with the correct quantity but the wrong authority cannot prove completion.
                await using var corrupt = new SqlCommand("""
                    UPDATE dbo.SupervisorProductionQualificationReceipt SET AuthorityReference = N'other'
                    WHERE ReceiptId = @completion;
                    """, connection);
                corrupt.Parameters.Add("@completion", System.Data.SqlDbType.UniqueIdentifier).Value = completion;
                Assert.Equal(1, await corrupt.ExecuteNonQueryAsync());
                var frozenReader = new SqlServerCompletedShiftIdealTimeReader(database.ConnectionString);
                Assert.Null(await frozenReader.ReadAsync(completion));
                await using var corruptDecision = new SqlCommand("""
                    UPDATE dbo.SupervisorProductionQualificationReceipt SET AuthorityReference = @authority
                    WHERE ReceiptId = @completion;
                    UPDATE dbo.SupervisorCompletionEvidence SET DecisionId = NEWID()
                    WHERE CompletionRevisionId = @completion;
                    """, connection);
                corruptDecision.Parameters.Add("@authority", System.Data.SqlDbType.NVarChar, 200).Value =
                    SqlServerSupervisorAuthoritativePublicationWriter.Authority;
                corruptDecision.Parameters.Add("@completion", System.Data.SqlDbType.UniqueIdentifier).Value = completion;
                Assert.Equal(2, await corruptDecision.ExecuteNonQueryAsync());
                Assert.Null(await frozenReader.ReadAsync(completion));
            }
            await using var counts = new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.SupervisorAcceptedShiftProduction;
                SELECT COUNT_BIG(*) FROM dbo.SupervisorAcceptedProductionVerification;
                """, connection);
            await using var rows = await counts.ExecuteReaderAsync();
            Assert.True(await rows.ReadAsync());
            Assert.Equal(reopened ? 0L : 1L, rows.GetInt64(0));
            Assert.True(await rows.NextResultAsync());
            Assert.True(await rows.ReadAsync());
            Assert.Equal(0L, rows.GetInt64(0));
            return;
        }
        var receipt = Guid.NewGuid();
        var verification = Guid.NewGuid();
        var publication = Guid.NewGuid();
        var workflow = new SqlServerCompletedShiftProductionWorkflow(database.ConnectionString);
        Assert.Equal(SqlServerCompletedShiftProductionWorkflow.Outcome.Held,
            await workflow.ProcessVerifiedPopulationAsync(completion, Guid.NewGuid(), Guid.NewGuid(),
                Guid.NewGuid(), 13, "population", "qualifier", "verifier"));
        await using (var count = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.SupervisorProductionQualificationReceipt", connection))
            Assert.Equal(0L, (long)(await count.ExecuteScalarAsync())!);
        var reconciled = await batch.ProcessAsync(from, before, 1, (candidate, _) =>
        {
            Assert.Equal(completion, candidate.CompletionRevisionId);
            return Task.FromResult<SqlServerCompletedShiftBatchProcessor.VerifiedPopulation?>(
                new(receipt, verification, publication, 12, "population", "qualifier", "verifier"));
        });
        Assert.Equal(reopened ? 0 : 1, reconciled.Published);
        Assert.Equal(0, reconciled.Held);
        Assert.Equal(0, reconciled.AlreadyPublished);
        Assert.False(reconciled.HasMore);
        Assert.Equal(reopened ? SqlServerCompletedShiftProductionWorkflow.Outcome.Held : SqlServerCompletedShiftProductionWorkflow.Outcome.AlreadyPublished,
            await workflow.ProcessVerifiedPopulationAsync(completion, receipt, verification,
                publication, 12, "population", "qualifier", "verifier"));
        Assert.Empty((await discovery.ReadAsync(from, before, 1)).Items);
        var idealReader = new SqlServerCompletedShiftIdealTimeReader(database.ConnectionString);
        var ideal = await idealReader.ReadAsync(publication);
        Guid machineId;
        await using (var machine = new SqlCommand(
            "SELECT MachineId FROM dbo.SupervisorShiftCompletion WHERE CompletionRevisionId = @completion", connection))
        {
            machine.Parameters.Add("@completion", System.Data.SqlDbType.UniqueIdentifier).Value = completion;
            machineId = (Guid)(await machine.ExecuteScalarAsync())!;
        }
        Assert.Equal(ideal, await idealReader.ReadForShiftAsync(machineId, "assignment", "shift", from, from.AddHours(8)));
        var acceptedIdeal = await new SqlServerSupervisorAcceptedIdealTimeReader(database.ConnectionString)
            .ReadAsync(machineId, "assignment", "shift", from, from.AddHours(8));
        if (reopened)
            Assert.Null(acceptedIdeal.IdealProductionSeconds);
        else
        {
            Assert.Equal(publication, acceptedIdeal.PublicationId);
            Assert.Equal(600m, acceptedIdeal.IdealProductionSeconds);
            Assert.Equal("completed-shift", acceptedIdeal.CycleSource);
        }
        Assert.Null(await idealReader.ReadForShiftAsync(Guid.NewGuid(), "assignment", "shift", from, from.AddHours(8)));
        Assert.Null(await idealReader.ReadForShiftAsync(machineId, "other", "shift", from, from.AddHours(8)));
        Assert.Null(await idealReader.ReadForShiftAsync(machineId, "assignment", "other", from, from.AddHours(8)));
        Assert.Null(await idealReader.ReadForShiftAsync(machineId, "assignment", "shift", from.AddMinutes(1), from.AddHours(8)));
        Assert.Null(await idealReader.ReadForShiftAsync(machineId, "assignment", "shift", from, from.AddHours(9)));
        if (reopened) Assert.Null(ideal);
        else
        {
            Assert.NotNull(ideal);
            Assert.Equal(completion, ideal.CompletionRevisionId);
            Assert.Equal(publication, ideal.PublicationId);
            Assert.Equal(12L, ideal.ProducedQuantity);
            Assert.Equal(50m, ideal.IdealCycleSeconds);
            Assert.Equal(600m, ideal.IdealProductionSeconds);
            Assert.Equal(10L, ideal.GoodQuantity);
            Assert.Equal(2L, ideal.RejectedQuantity);
        }
        Assert.Null(await new SqlServerCompletedShiftIdealTimeReader(database.ConnectionString).ReadAsync(Guid.NewGuid()));
        var quality = await new SqlServerAcceptedShiftQualityReader(database.ConnectionString).ReadAsync(publication);
        if (reopened) Assert.Null(quality);
        else
        {
            Assert.NotNull(quality);
            Assert.Equal(12L, quality.ProducedQuantity);
            Assert.Equal(10L, quality.GoodQuantity);
            Assert.Equal(2L, quality.RejectedQuantity);
            var machine = new MachineId(machineId);
            var occurrence = new ShiftOccurrenceId(new SiteId("site"), new ShiftScheduleAssignmentId("assignment"),
                new ShiftId("shift"), from, from.AddHours(8));
            var day = new ProductionDayId(occurrence.SiteId, new DateOnly(2026, 1, 1));
            var stream = MetricInputStreamId.ForMachine(machine);
            var processor = new MetricAggregationProcessorId($"completion-cut-{Guid.NewGuid():N}");
            var inputs = new SqlServerMetricInputStore(database.ConnectionString);
            var aggregation = new SqlServerMetricAggregationStore(database.ConnectionString);
            var fact = new DurableMetricInputFact
            {
                Id = new MetricInputFactId(Guid.NewGuid().ToString("D")),
                Key = MetricInputFactKeys.PartCountIncrement,
                Value = 12, Unit = MetricInputFactUnits.Count,
                StartsAtUtc = occurrence.EndsAtUtc.AddTicks(-1), EndsAtUtc = occurrence.EndsAtUtc,
                CompanyId = new CompanyId("company"), SiteId = occurrence.SiteId, MachineId = machine,
                ShiftId = occurrence.ShiftId, ShiftScheduleAssignmentId = occurrence.ShiftScheduleAssignmentId,
                ProductionOrderId = new ProductionOrderId("WO"), PartId = new PartId("PART"),
                OperationId = new OperationId("OP"),
                SourceQuantityEvidenceId = new ProductionQuantityEvidenceId($"supervisor-publication:{publication:D}"),
            };
            var produced = await inputs.AppendAsync(new DurableMetricInputAppend(stream, fact, occurrence, day), CancellationToken.None);
            var a1 = new MetricAggregationCheckpoint(processor, stream, produced.Position);
            await aggregation.CommitAsync(new MetricAggregationCommit(processor, null, a1, [produced]), CancellationToken.None);
            Assert.Null(await idealReader.ReadAtAggregationCutAsync(a1, machine, occurrence));
            var good = await inputs.AppendAsync(new DurableMetricInputAppend(stream, fact with
            {
                Id = new MetricInputFactId(Guid.NewGuid().ToString("D")), Key = MetricInputFactKeys.GoodQuantity, Value = 10,
            }, occurrence, day), CancellationToken.None);
            var rejected = await inputs.AppendAsync(new DurableMetricInputAppend(stream, fact with
            {
                Id = new MetricInputFactId(Guid.NewGuid().ToString("D")), Key = MetricInputFactKeys.RejectedQuantity, Value = 2,
            }, occurrence, day), CancellationToken.None);
            var a2 = new MetricAggregationCheckpoint(processor, stream, rejected.Position);
            await aggregation.CommitAsync(new MetricAggregationCommit(processor, a1, a2, [good, rejected]), CancellationToken.None);
            Assert.Equal(ideal, await idealReader.ReadAtAggregationCutAsync(a2, machine, occurrence));
            Assert.Null(await idealReader.ReadAtAggregationCutAsync(a1, machine, occurrence));

            // Independently verified publications must retain the verifier's authority binding.
            await using var corrupt = new SqlCommand("""
                UPDATE dbo.SupervisorAcceptedProductionVerification SET AuthorityReference = N'other'
                WHERE ReceiptId = @receipt;
                """, connection);
            corrupt.Parameters.Add("@receipt", System.Data.SqlDbType.UniqueIdentifier).Value = receipt;
            Assert.Equal(1, await corrupt.ExecuteNonQueryAsync());
            Assert.Null(await idealReader.ReadAsync(publication));
            Assert.Null(await idealReader.ReadForShiftAsync(machineId, "assignment", "shift", from, from.AddHours(8)));
            Assert.Null(await idealReader.ReadAtAggregationCutAsync(a2, machine, occurrence));
        }
    }

    private static async Task AssertCanonicalReferenceTimeProofAsync(
        string connectionString, SqlConnection connection, Guid completion, DateTimeOffset start,
        SqlServerCompletedShiftIdealTimeReader.Evidence frozen, bool reopenDuringRead)
    {
        Guid machineId;
        await using (var query = new SqlCommand(
            "SELECT MachineId FROM dbo.SupervisorShiftCompletion WHERE CompletionRevisionId = @completion", connection))
        {
            query.Parameters.Add("@completion", System.Data.SqlDbType.UniqueIdentifier).Value = completion;
            machineId = (Guid)(await query.ExecuteScalarAsync())!;
        }
        var machine = new MachineId(machineId);
        var occurrence = new ShiftOccurrenceId(new SiteId("site"), new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"), start, start.AddHours(8));
        var day = new ProductionDayId(occurrence.SiteId, DateOnly.FromDateTime(start.UtcDateTime));
        var stream = MetricInputStreamId.ForMachine(machine);
        var processor = new MetricAggregationProcessorId($"completed-reference-{Guid.NewGuid():N}");
        var inputs = new SqlServerMetricInputStore(connectionString);
        var aggregation = new SqlServerMetricAggregationStore(connectionString);
        var sourceId = new ProductionQuantityEvidenceId($"supervisor-publication:{completion:D}");
        var fact = new DurableMetricInputFact
        {
            Id = new MetricInputFactId(Guid.NewGuid().ToString("D")),
            Key = MetricInputFactKeys.PartCountIncrement, Value = 12, Unit = MetricInputFactUnits.Count,
            StartsAtUtc = occurrence.EndsAtUtc.AddTicks(-1), EndsAtUtc = occurrence.EndsAtUtc,
            CompanyId = new CompanyId("company"), SiteId = occurrence.SiteId, MachineId = machine,
            ShiftId = occurrence.ShiftId, ShiftScheduleAssignmentId = occurrence.ShiftScheduleAssignmentId,
            ProductionOrderId = new ProductionOrderId("WO"), PartId = new PartId("PART"),
            OperationId = new OperationId("OP"), SourceQuantityEvidenceId = sourceId,
        };
        var produced = await inputs.AppendAsync(new DurableMetricInputAppend(stream, fact, occurrence, day), CancellationToken.None);
        var good = await inputs.AppendAsync(new DurableMetricInputAppend(stream, fact with
        {
            Id = new MetricInputFactId(Guid.NewGuid().ToString("D")), Key = MetricInputFactKeys.GoodQuantity, Value = 10,
        }, occurrence, day), CancellationToken.None);
        var rejected = await inputs.AppendAsync(new DurableMetricInputAppend(stream, fact with
        {
            Id = new MetricInputFactId(Guid.NewGuid().ToString("D")), Key = MetricInputFactKeys.RejectedQuantity, Value = 2,
        }, occurrence, day), CancellationToken.None);
        var a1 = new MetricAggregationCheckpoint(processor, stream, rejected.Position);
        await aggregation.CommitAsync(new MetricAggregationCommit(processor, null, a1, [produced, good, rejected]), CancellationToken.None);

        var reader = new SqlServerCompletedShiftIdealTimeReader(connectionString);
        Assert.Equal(frozen, await reader.ReadAtAggregationCutAsync(a1, machine, occurrence));
        Assert.Null(await reader.ReadAtReferenceTimeCutAsync(a1, machine, occurrence));
        var convergence = new SqlServerProductionReferenceTimeConvergenceCoordinator(connectionString);
        var completed = await convergence.ConvergeAsync(a1, machine, null);
        Assert.True(completed.IsCompleted);
        var proof = await reader.ReadAtReferenceTimeCutAsync(a1, machine, occurrence);

        Assert.NotNull(frozen);
        var missingMachine = new MachineId(Guid.NewGuid());
        var batch = await reader.ReadForShiftsAsync([(machine, occurrence), (missingMachine, occurrence), (machine, occurrence)]);
        Assert.Equal(new SqlServerCompletedShiftIdealTimeReader.Evidence?[] { frozen, null, frozen }, batch);
        var repeated = Enumerable.Repeat((machine, occurrence), 129).ToArray();
        Assert.All(await reader.ReadForShiftsAsync(repeated), item => Assert.Equal(frozen, item));
        Assert.Empty(await reader.ReadForShiftsAsync([]));
        Assert.NotNull(proof);
        Assert.Equal(frozen, proof.Completion);
        Assert.Equal(day, proof.ProductionDayId);
        Assert.Equal(a1, proof.Cut.AggregationRevision);
        Assert.Equal(completed.CompletedReferenceTimeRevision, proof.Cut.ReferenceTimeRevision);

        var qualifier = new SqlServerShiftCompletionOeeQualifier(connectionString);
        var report = new ProductionDayShiftOperationalMetricReport(
            new OperationalMetricReportingSource(machine, new OperationalMetricProjectionProcessorId("projection")),
            day, new ProductionLineId("line"), occurrence, OperationalMetricEvaluationContextKey.Unpartitioned, a1, []);
        var operands = new AggregateOeeOperands(800, 1000, 600, 10, 12);
        Assert.True(await qualifier.IsQualifiedAsync(report, operands, CancellationToken.None));
        Assert.False(await qualifier.IsQualifiedAsync(report, operands with { IdealProductionDuration = 601 }, CancellationToken.None));
        Assert.False(await qualifier.IsQualifiedAsync(report, operands with { GoodQuantity = 9 }, CancellationToken.None));
        Assert.False(await qualifier.IsQualifiedAsync(report, operands with { TotalQuantity = 13 }, CancellationToken.None));

        ProductionDayShiftOperationalMetricReport AtCut(MetricAggregationCheckpoint? cut, ProductionDayId productionDay) =>
            new(report.Source, productionDay, report.ProductionLineId, occurrence, report.ContextKey, cut, []);

        async Task AssertBatchAsync(ShiftCompletionOeeRequest[] requests, ShiftCompletionOeeBlocker[] expected)
        {
            var actual = await qualifier.ReadBlockersAsync(requests, CancellationToken.None);
            Assert.Equal(expected, actual.ToArray());
            for (var i = 0; i < requests.Length; i++)
                Assert.Equal(await qualifier.ReadBlockerAsync(requests[i].Report, requests[i].Operands, CancellationToken.None), actual[i]);
        }

        var validRequest = new ShiftCompletionOeeRequest(report, operands);

        foreach (var population in new[] { 1, 10, 25, 50, 100 })
        {
            var requests = Enumerable.Repeat(validRequest, population).ToArray();

            using var singleCounter = new CompletionAuthoritySqlCounter(
                connectionString);
            using var batchCounter = new CompletionAuthoritySqlCounter(
                connectionString);

            var singleQualifier = new SqlServerShiftCompletionOeeQualifier(
                singleCounter.ConnectionString);
            var batchQualifier = new SqlServerShiftCompletionOeeQualifier(
                batchCounter.ConnectionString);

            var expected = new ShiftCompletionOeeBlocker[population];

            for (var i = 0; i < population; i++)
            {
                expected[i] = await singleQualifier.ReadBlockerAsync(
                    requests[i].Report,
                    requests[i].Operands,
                    CancellationToken.None);
            }

            var actual = await batchQualifier.ReadBlockersAsync(
                requests, CancellationToken.None);

            Assert.Equal(expected, actual.ToArray());
            Assert.All(actual, blocker =>
                Assert.Equal(ShiftCompletionOeeBlocker.None, blocker));

            var singleCommands = singleCounter.Executions;
            var batchCommands = batchCounter.Executions;

            Assert.NotEmpty(singleCommands);
            Assert.NotEmpty(batchCommands);
            Assert.All(singleCommands, execution => Assert.False(execution.Failed));
            Assert.All(batchCommands, execution => Assert.False(execution.Failed));

            Assert.Equal(0, singleCounter.PendingCount);
            Assert.Equal(0, batchCounter.PendingCount);
            Assert.Null(singleCounter.ListenerError);
            Assert.Null(batchCounter.ListenerError);

            if (population > 1)
                Assert.True(batchCommands.Length < singleCommands.Length);

            var reduction = 100d *
                (singleCommands.Length - batchCommands.Length) /
                singleCommands.Length;

            Console.WriteLine(
                $"Completion SQL benchmark: Requests={population} " +
                $"SingleCommands={singleCommands.Length} " +
                $"BatchCommands={batchCommands.Length} " +
                $"Reduction={reduction:F2}% " +
                $"SingleSqlMs={singleCommands.Sum(x => x.ElapsedMilliseconds):F3} " +
                $"BatchSqlMs={batchCommands.Sum(x => x.ElapsedMilliseconds):F3}");
        }

        var wrongDay = new ProductionDayId(day.SiteId, day.BusinessDate.AddDays(1));
        await AssertBatchAsync(
            [validRequest, new(AtCut(null, day), operands), new(AtCut(a1, wrongDay), operands),
             new(report, operands with { GoodQuantity = 9 }), new(report, operands with { TotalQuantity = 13 }),
             new(report, operands with { IdealProductionDuration = 601 }), validRequest],
            [ShiftCompletionOeeBlocker.None, ShiftCompletionOeeBlocker.CompletionProofUnavailable,
             ShiftCompletionOeeBlocker.CompletionIdentityMismatch, ShiftCompletionOeeBlocker.CompletionQuantityMismatch,
             ShiftCompletionOeeBlocker.CompletionQuantityMismatch, ShiftCompletionOeeBlocker.CompletionReferenceTimeMismatch,
             ShiftCompletionOeeBlocker.None]);
        Assert.Empty(await qualifier.ReadBlockersAsync([], CancellationToken.None));
        using var cancelledBatch = new CancellationTokenSource();
        cancelledBatch.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            _ = await qualifier.ReadBlockersAsync([validRequest], cancelledBatch.Token);
        });

        // The same source and position under another processor do not establish its authority.
        var otherProcessor = new MetricAggregationProcessorId($"completion-isolation-{Guid.NewGuid():N}");
        var otherCut = new MetricAggregationCheckpoint(otherProcessor, stream, a1.Position);
        await aggregation.CommitAsync(new MetricAggregationCommit(otherProcessor, null, otherCut,
            [produced, good, rejected]), CancellationToken.None);
        Assert.Equal(frozen, await reader.ReadAtAggregationCutAsync(otherCut, machine, occurrence));
        Assert.Null(await reader.ReadAtReferenceTimeCutAsync(otherCut, machine, occurrence));
        var otherRequest = new ShiftCompletionOeeRequest(AtCut(otherCut, day), operands);
        await AssertBatchAsync([otherRequest, validRequest, otherRequest, validRequest],
            [ShiftCompletionOeeBlocker.CompletionProofUnavailable, ShiftCompletionOeeBlocker.None,
             ShiftCompletionOeeBlocker.CompletionProofUnavailable, ShiftCompletionOeeBlocker.None]);
        await AssertBatchAsync([validRequest, otherRequest],
            [ShiftCompletionOeeBlocker.None, ShiftCompletionOeeBlocker.CompletionProofUnavailable]);

        // Directly exercise the defensive guard: the public reader constructs its proof
        // with the requested checkpoint, so a mismatched proof cannot be supplied through it.
        var qualify = typeof(SqlServerShiftCompletionOeeQualifier).GetMethod("Qualify",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(qualify);
        var mismatchedProof = proof with
        {
            Cut = new ProductionReferenceTimePublicationCut(otherCut, proof.Cut.ReferenceTimeRevision),
        };
        Assert.Equal(ShiftCompletionOeeBlocker.CompletionRevisionMismatch,
            Assert.IsType<ShiftCompletionOeeBlocker>(qualify.Invoke(null, [report, operands, a1, mismatchedProof])));
        Assert.Equal(ShiftCompletionOeeBlocker.None,
            Assert.IsType<ShiftCompletionOeeBlocker>(qualify.Invoke(null, [report, operands, a1, proof])));

        // A later cut with no new produced source must still have its own completed transition.
        var running = await inputs.AppendAsync(new DurableMetricInputAppend(stream, fact with
        {
            Id = new MetricInputFactId(Guid.NewGuid().ToString("D")), Key = MetricInputFactKeys.RunningDuration,
            Unit = MetricInputFactUnits.Seconds, Value = 100, StartsAtUtc = occurrence.StartsAtUtc,
            EndsAtUtc = occurrence.StartsAtUtc.AddSeconds(100), SourceQuantityEvidenceId = null,
        }, occurrence, day), CancellationToken.None);
        var a2 = new MetricAggregationCheckpoint(processor, stream, running.Position);
        await aggregation.CommitAsync(new MetricAggregationCommit(processor, a1, a2, [running]), CancellationToken.None);
        Assert.Null(await reader.ReadAtReferenceTimeCutAsync(a2, machine, occurrence));
        var pending = await new SqlServerProductionReferenceTimePublicationTransitionStore(connectionString)
            .BeginAsync(processor, a2.Position, a1.Position, proof.Cut.ReferenceTimeRevision, null);
        Assert.False(pending.IsCompleted);
        var transitions = new SqlServerProductionReferenceTimePublicationTransitionStore(connectionString);
        var missing = new MetricInputPosition(ulong.MaxValue);
        var targets = new[] { a2.Position, missing, a1.Position, a2.Position };
        var transitionBatch = await transitions.ReadManyAsync(processor, targets);
        Assert.Equal(new ProductionReferenceTimePublicationTransition?[] { pending, null, completed, pending }, transitionBatch);
        Assert.Empty(await transitions.ReadManyAsync(processor, []));
        var boundary = Enumerable.Range(0, 128).Select(i => new MetricInputPosition(ulong.MaxValue - (ulong)i))
            .Append(a1.Position).ToArray();
        var boundaryResults = await transitions.ReadManyAsync(processor, boundary);
        Assert.All(boundaryResults.Take(128), item => Assert.Null(item));
        Assert.Equal(completed, boundaryResults[128]);
        using var cancelledTransitions = new CancellationTokenSource();
        cancelledTransitions.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            _ = await transitions.ReadManyAsync(processor, targets, cancelledTransitions.Token);
        });
        Assert.Null(await reader.ReadAtReferenceTimeCutAsync(a2, machine, occurrence));
        var laterRequest = new ShiftCompletionOeeRequest(AtCut(a2, day), operands);
        await AssertBatchAsync([laterRequest, validRequest, laterRequest],
            [ShiftCompletionOeeBlocker.CompletionProofUnavailable, ShiftCompletionOeeBlocker.None,
             ShiftCompletionOeeBlocker.CompletionProofUnavailable]);
        var carried = await convergence.ConvergeAsync(a2, machine, a1.Position);
        Assert.True(carried.IsCompleted);
        Assert.Equal(new ProductionReferenceTimePublicationTransition?[] { carried, null, completed, carried },
            await transitions.ReadManyAsync(processor, targets));
        var later = await reader.ReadAtReferenceTimeCutAsync(a2, machine, occurrence);
        Assert.NotNull(later);
        Assert.Equal(a2, later.Cut.AggregationRevision);
        Assert.Equal(proof.Cut.ReferenceTimeRevision, later.Cut.ReferenceTimeRevision);
        Assert.Equal(proof, await reader.ReadAtReferenceTimeCutAsync(a1, machine, occurrence));

        await AssertBatchAsync([laterRequest, validRequest, laterRequest],
            [ShiftCompletionOeeBlocker.None, ShiftCompletionOeeBlocker.None, ShiftCompletionOeeBlocker.None]);

        if (reopenDuringRead)
        {
            var requests = new SqlServerCompletedShiftIdealTimeReader.ReferenceTimeRequest[]
            {
                new(a1, machine, occurrence), new(a2, machine, occurrence), new(a1, machine, occurrence),
            };
            var before = await reader.ReadAtReferenceTimeCutsAsync(requests);
            Assert.Equal(new[] { proof, later, proof }, before.ToArray());
            var calls = 0;
            var after = await reader.ReadAtReferenceTimeCutsAsync(requests, beforeRevalidation: async (matchedCount, token) =>
            {
                Assert.Equal(3, matchedCount);
                calls++;
                await using var reopen = new SqlCommand("""
                    INSERT dbo.SupervisorShiftCompletion
                        (CompletionRevisionId, MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                         ShiftEndsAtUtc, RevisionNumber, IsCompleted, RecordedBy, RecordedAtUtc, Reason)
                    SELECT NEWID(), MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc,
                           ShiftEndsAtUtc, RevisionNumber + 1, 0, N'operator', DATEADD(minute, 1, RecordedAtUtc), N'Correction'
                    FROM dbo.SupervisorShiftCompletion WHERE CompletionRevisionId = @completion;
                    """, connection);
                reopen.Parameters.Add("@completion", System.Data.SqlDbType.UniqueIdentifier).Value = completion;
                Assert.Equal(1, await reopen.ExecuteNonQueryAsync(token));
            });
            Assert.Equal(1, calls);
            Assert.Equal(3, after.Count);
            Assert.All(after, item => Assert.Null(item));
            Assert.Null(await reader.ReadAtReferenceTimeCutAsync(a1, machine, occurrence));
            await AssertBatchAsync([validRequest, laterRequest],
                [ShiftCompletionOeeBlocker.CompletionProofUnavailable, ShiftCompletionOeeBlocker.CompletionProofUnavailable]);
            return;
        }

        // Even the same ideal seconds are not sufficient if the recorded standard identity is wrong.
        // This is a disposable isolated acceptance database, not a repair of published evidence.
        await using var corrupt = new SqlCommand("""
            UPDATE dbo.ProductionReferenceTimeOutcome SET SelectedStandardVersionId = N'other-standard'
            WHERE SourceQuantityEvidenceId = @source;
            """, connection);
        corrupt.Parameters.Add("@source", System.Data.SqlDbType.NVarChar, 256).Value = sourceId.Value;
        Assert.Equal(1, await corrupt.ExecuteNonQueryAsync());
        Assert.Equal(frozen, await reader.ReadAtAggregationCutAsync(a2, machine, occurrence));
        Assert.Null(await reader.ReadAtReferenceTimeCutAsync(a1, machine, occurrence));
        Assert.Null(await reader.ReadAtReferenceTimeCutAsync(a2, machine, occurrence));
        Assert.False(await qualifier.IsQualifiedAsync(report, operands, CancellationToken.None));
        await AssertBatchAsync([validRequest, laterRequest],
            [ShiftCompletionOeeBlocker.CompletionProofUnavailable, ShiftCompletionOeeBlocker.CompletionProofUnavailable]);
    }

}
