using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerHistoricalProductionReportingIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsHistoricalRosterAndTargetEvidenceInFourCommands(
        bool snapshot)
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using (var connection =
            new SqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();

            await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
                connection,
                TimeSpan.FromMinutes(2),
                CancellationToken.None);

            await using var command = connection.CreateCommand();

            command.CommandText = snapshot
                ? "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;"
                : "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION OFF;";

            await command.ExecuteNonQueryAsync();
        }

        var site = new SiteId("HISTORICAL-PRODUCTION-SITE");
        var first = new DateOnly(2026, 10, 17);
        var last = first.AddDays(14);

        HistoricalProductionSource[] sources =
        [
            new(MachineId.New(), site),
            new(MachineId.New(), site)
        ];

        var rosterStore =
            new SqlServerMachineShiftOccurrenceRosterStore(
                database.ConnectionString);

        var targetStore =
            new SqlServerSupervisorShiftTargetStore(
                database.ConnectionString);

        var expectedTargets =
            new Dictionary<(MachineId, ShiftOccurrenceId), Guid>();

        for (var machineIndex = 0;
             machineIndex < sources.Length;
             machineIndex++)
        {
            var source = sources[machineIndex];

            var line = new ProductionLineId(
                $"HISTORICAL-LINE-{machineIndex}");

            for (var offset = 0; offset < 15; offset++)
            {
                var date = first.AddDays(offset);
                var day = new ProductionDayId(site, date);

                var ownerships =
                    new List<MachineShiftOccurrenceOwnership>();

                if (machineIndex == 0 || offset >= 8)
                {
                    for (var shiftIndex = 0;
                         shiftIndex < 3;
                         shiftIndex++)
                    {
                        var start = new DateTimeOffset(
                            date.ToDateTime(TimeOnly.MinValue),
                            TimeSpan.Zero).AddHours(shiftIndex * 8);

                        var shift = new ShiftOccurrenceId(
                            site,
                            new ShiftScheduleAssignmentId(
                                $"ASSIGN-{machineIndex}-{shiftIndex}"),
                            new ShiftId($"SHIFT-{shiftIndex}"),
                            start,
                            start.AddHours(8));

                        ownerships.Add(
                            new MachineShiftOccurrenceOwnership(
                                source.MachineId, line, shift, day));
                    }
                }

                var roster = new MachineShiftOccurrenceRoster(
                    source.MachineId,
                    line,
                    day,
                    new MachineShiftOccurrenceRosterRevision(1),
                    ownerships);

                await rosterStore.CommitAsync(
                    new MachineShiftOccurrenceRosterCommit(null, roster),
                    CancellationToken.None);

                foreach (var ownership in ownerships)
                {
                    var shift = ownership.ShiftOccurrenceId;

                    var initial = new SupervisorShiftTargetRevision(
                        Guid.NewGuid(),
                        source.MachineId.Value,
                        shift.ShiftScheduleAssignmentId.Value,
                        shift.ShiftId.Value,
                        shift.StartsAtUtc,
                        shift.EndsAtUtc,
                        1,
                        100m,
                        "pieces",
                        null,
                        null,
                        null,
                        null,
                        "historical-test",
                        shift.StartsAtUtc);

                    var revised = initial with
                    {
                        TargetRevisionId = Guid.NewGuid(),
                        RevisionNumber = 2,
                        TargetQuantity = 125m,
                        RevisionReason = "Revised production plan",
                        RecordedAtUtc = shift.StartsAtUtc.AddMinutes(1)
                    };

                    Assert.True(await targetStore.AppendAsync(
                        initial, null));

                    Assert.True(await targetStore.AppendAsync(
                        revised, initial.TargetRevisionId));

                    expectedTargets.Add(
                        (source.MachineId, shift),
                        revised.TargetRevisionId);
                }
            }
        }

        Assert.Equal(66, expectedTargets.Count);

        using var counter =
            new CompletionAuthoritySqlCounter(database.ConnectionString);

        var reader = new SqlServerHistoricalProductionEvidenceReader(
            counter.ConnectionString);

        var request = new HistoricalProductionRequest(
            first, last, sources);

        var evidence = await reader.ReadAsync(
            request, CancellationToken.None);

        Assert.Equal(30, evidence.Count);
        Assert.Equal(4, counter.Executions.Length);

        Assert.Equal(8, evidence.Count(row =>
            row.Roster is not null &&
            row.Roster.Occurrences.Count == 0));

        Assert.All(evidence, row => Assert.NotNull(row.Roster));

        var occurrences = evidence
            .SelectMany(row => row.Occurrences)
            .ToArray();

        Assert.Equal(66, occurrences.Length);

        foreach (var occurrence in occurrences)
        {
            Assert.Equal(2, occurrence.TargetRevisions.Count);
            Assert.Null(occurrence.AcceptedProduction);

            var latest = Assert.Single(
                occurrence.TargetRevisions,
                revision => revision.RevisionNumber == 2);

            Assert.Equal(125m, latest.TargetQuantity);

            Assert.Equal(
                expectedTargets[
                    (occurrence.Ownership.MachineId,
                     occurrence.Ownership.ShiftOccurrenceId)],
                latest.TargetRevisionId);
        }

        var service = new HistoricalProductionReportingService(reader);

        var report = await service.ReadAsync(
            request, CancellationToken.None);

        Assert.Equal(8, counter.Executions.Length);

        Assert.Equal(30, report.ExpectedMachineDays);
        Assert.Equal(30, report.CoveredMachineDays);
        Assert.Equal(8, report.UnscheduledMachineDays);
        Assert.Equal(15, report.CoveredDays);
        Assert.Equal(0, report.QualifiedDays);

        Assert.Equal(
            HistoricalProductionResultStatus.Unavailable,
            report.Total.Status);

        Assert.Equal("IncompleteEvidence", report.Total.Reason);
        Assert.Equal(66, report.Total.ScheduledOccurrences);
        Assert.Equal(0, report.Total.QualifiedOccurrences);

        Assert.Null(report.Total.PlannedQuantity);
        Assert.Null(report.Total.AcceptedQuantity);
        Assert.Null(report.Total.AttainmentPercent);

        foreach (var occurrence in report.MachineDays
                     .SelectMany(row => row.Occurrences))
        {
            Assert.Equal(
                "AcceptedProductionMissing",
                occurrence.Result.Reason);

            Assert.Equal(2, occurrence.TargetRevisionNumber);

            Assert.Equal(
                expectedTargets[
                    (occurrence.Ownership.MachineId,
                     occurrence.Ownership.ShiftOccurrenceId)],
                occurrence.TargetRevisionId);
        }

        Assert.Null(counter.ListenerError);
        Assert.Equal(0, counter.PendingCount);

        Assert.All(counter.Executions,
            execution => Assert.False(execution.Failed));
    }

    [Fact]
    public async Task MissingAndExplicitEmptyRosterRemainDistinct()
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using (var connection =
            new SqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();

            await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
                connection,
                TimeSpan.FromMinutes(2),
                CancellationToken.None);
        }

        var site = new SiteId("HISTORICAL-EMPTY-SITE");
        var date = new DateOnly(2026, 10, 17);
        var day = new ProductionDayId(site, date);

        var covered = new HistoricalProductionSource(
            MachineId.New(), site);

        var missing = new HistoricalProductionSource(
            MachineId.New(), site);

        var store = new SqlServerMachineShiftOccurrenceRosterStore(
            database.ConnectionString);

        await store.CommitAsync(
            new MachineShiftOccurrenceRosterCommit(
                null,
                new MachineShiftOccurrenceRoster(
                    covered.MachineId,
                    new ProductionLineId("EMPTY-LINE"),
                    day,
                    new MachineShiftOccurrenceRosterRevision(1),
                    [])),
            CancellationToken.None);

        using var counter =
            new CompletionAuthoritySqlCounter(database.ConnectionString);

        var service = new HistoricalProductionReportingService(
            new SqlServerHistoricalProductionEvidenceReader(
                counter.ConnectionString));

        var report = await service.ReadAsync(
            new HistoricalProductionRequest(
                date, date, [covered, missing]),
            CancellationToken.None);

        Assert.Equal(2, report.ExpectedMachineDays);
        Assert.Equal(1, report.CoveredMachineDays);
        Assert.Equal(1, report.UnscheduledMachineDays);
        Assert.Equal(0, report.CoveredDays);

        Assert.Equal("MissingRosterCoverage", report.Total.Reason);
        Assert.Null(report.Total.AcceptedQuantity);

        Assert.Single(report.MachineDays, row =>
            row.RosterStatus ==
                HistoricalProductionRosterStatus.Unscheduled);

        Assert.Single(report.MachineDays, row =>
            row.RosterStatus ==
                HistoricalProductionRosterStatus.Missing);

        // Isolation query and roster batch only.
        Assert.Equal(2, counter.Executions.Length);
        Assert.Equal(0, counter.PendingCount);
        Assert.Null(counter.ListenerError);
    }

    [Fact]
    public async Task InvalidAndCancelledRequestsDoNotExecuteSql()
    {
        using var counter = new CompletionAuthoritySqlCounter(
            "Server=localhost;Database=FactoryConnect_Invalid;Integrated Security=true;");

        var reader = new SqlServerHistoricalProductionEvidenceReader(
            counter.ConnectionString);

        var date = new DateOnly(2026, 10, 17);

        await Assert.ThrowsAsync<ArgumentException>(
            async () => await reader.ReadAsync(
                new HistoricalProductionRequest(date, date, []),
                CancellationToken.None));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await reader.ReadAsync(
                new HistoricalProductionRequest(
                    date,
                    date,
                    [new HistoricalProductionSource(
                        MachineId.New(), new SiteId("SITE"))]),
                cancellation.Token));

        Assert.Empty(counter.Executions);
        Assert.Equal(0, counter.PendingCount);
        Assert.Null(counter.ListenerError);
    }

    [Theory]
    [InlineData(false, "complete")]
    [InlineData(true, "complete")]
    [InlineData(false, "zero")]
    [InlineData(true, "zero")]
    [InlineData(false, "missing")]
    [InlineData(true, "missing")]
    [InlineData(false, "unit")]
    [InlineData(true, "unit")]
    public async Task ReadsPopulatedHistoricalProduction(
        bool snapshot, string scenario)
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using (var connection =
            new SqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();

            await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
                connection,
                TimeSpan.FromMinutes(2),
                CancellationToken.None);

            await using var command = connection.CreateCommand();

            command.CommandText = snapshot
                ? "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;"
                : "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION OFF;";

            await command.ExecuteNonQueryAsync();
        }

        var site = new SiteId("HISTORICAL-PRODUCTION-SITE");
        var first = new DateOnly(2026, 10, 17);
        var last = first.AddDays(14);

        HistoricalProductionSource[] sources =
        [
            new(MachineId.New(), site),
            new(MachineId.New(), site)
        ];

        var rosterStore =
            new SqlServerMachineShiftOccurrenceRosterStore(
                database.ConnectionString);

        var targetStore =
            new SqlServerSupervisorShiftTargetStore(
                database.ConnectionString);

        var expectedTargets =
            new Dictionary<(MachineId, ShiftOccurrenceId), Guid>();

        var expectedPublications =
            new Dictionary<(MachineId, ShiftOccurrenceId), Guid>();

        var expectedQuantities =
            new Dictionary<(MachineId, ShiftOccurrenceId), long>();

        (MachineId, ShiftOccurrenceId)? exceptionalOccurrence = null;

        await using var seedConnection =
            new SqlConnection(database.ConnectionString);

        await seedConnection.OpenAsync();

        for (var machineIndex = 0;
             machineIndex < sources.Length;
             machineIndex++)
        {
            var source = sources[machineIndex];

            var line = new ProductionLineId(
                $"HISTORICAL-LINE-{machineIndex}");

            for (var offset = 0; offset < 15; offset++)
            {
                var date = first.AddDays(offset);
                var day = new ProductionDayId(site, date);

                var ownerships =
                    new List<MachineShiftOccurrenceOwnership>();

                if (machineIndex == 0 || offset >= 8)
                {
                    for (var shiftIndex = 0;
                         shiftIndex < 3;
                         shiftIndex++)
                    {
                        var start = new DateTimeOffset(
                            date.ToDateTime(TimeOnly.MinValue),
                            TimeSpan.Zero).AddHours(shiftIndex * 8);

                        var shift = new ShiftOccurrenceId(
                            site,
                            new ShiftScheduleAssignmentId(
                                $"ASSIGN-{machineIndex}-{shiftIndex}"),
                            new ShiftId($"SHIFT-{shiftIndex}"),
                            start,
                            start.AddHours(8));

                        ownerships.Add(
                            new MachineShiftOccurrenceOwnership(
                                source.MachineId, line, shift, day));
                    }
                }

                var roster = new MachineShiftOccurrenceRoster(
                    source.MachineId,
                    line,
                    day,
                    new MachineShiftOccurrenceRosterRevision(1),
                    ownerships);

                await rosterStore.CommitAsync(
                    new MachineShiftOccurrenceRosterCommit(null, roster),
                    CancellationToken.None);

                foreach (var ownership in ownerships)
                {
                    var shift = ownership.ShiftOccurrenceId;

                    var initial = new SupervisorShiftTargetRevision(
                        Guid.NewGuid(),
                        source.MachineId.Value,
                        shift.ShiftScheduleAssignmentId.Value,
                        shift.ShiftId.Value,
                        shift.StartsAtUtc,
                        shift.EndsAtUtc,
                        1,
                        100m,
                        "pieces",
                        null,
                        null,
                        null,
                        null,
                        "historical-test",
                        shift.StartsAtUtc);

                    var revised = initial with
                    {
                        TargetRevisionId = Guid.NewGuid(),
                        RevisionNumber = 2,
                        TargetQuantity = 125m,
                        RevisionReason = "Revised production plan",
                        RecordedAtUtc = shift.StartsAtUtc.AddMinutes(1)
                    };

                    Assert.True(await targetStore.AppendAsync(
                        initial, null));

                    Assert.True(await targetStore.AppendAsync(
                        revised, initial.TargetRevisionId));

                    expectedTargets.Add(
                        (source.MachineId, shift),
                        revised.TargetRevisionId);

                    var key = (source.MachineId, shift);
                    var firstOccurrence = expectedTargets.Count == 1;

                    if (firstOccurrence)
                    {
                        exceptionalOccurrence = key;
                    }

                    if (firstOccurrence && scenario == "missing")
                    {
                        continue;
                    }

                    var quantity =
                        firstOccurrence && scenario == "zero"
                            ? 0L : 100L;

                    var unit =
                        firstOccurrence && scenario == "unit"
                            ? "cycles" : "pieces";

                    var publication = Guid.NewGuid();

                    await SeedHistoricalPublicationAsync(
                        seedConnection,
                        publication,
                        ownership,
                        quantity,
                        unit);

                    expectedPublications.Add(key, publication);
                    expectedQuantities.Add(key, quantity);
                }
            }
        }

        Assert.Equal(66, expectedTargets.Count);

        using var counter =
            new CompletionAuthoritySqlCounter(database.ConnectionString);

        var reader = new SqlServerHistoricalProductionEvidenceReader(
            counter.ConnectionString);

        var request = new HistoricalProductionRequest(
            first, last, sources);

        var evidence = await reader.ReadAsync(
            request, CancellationToken.None);

        Assert.Equal(30, evidence.Count);
        Assert.Equal(4, counter.Executions.Length);

        Assert.Equal(8, evidence.Count(row =>
            row.Roster is not null &&
            row.Roster.Occurrences.Count == 0));

        Assert.All(evidence, row => Assert.NotNull(row.Roster));

        var occurrences = evidence
            .SelectMany(row => row.Occurrences)
            .ToArray();

        Assert.Equal(66, occurrences.Length);

        foreach (var occurrence in occurrences)
        {
            Assert.Equal(2, occurrence.TargetRevisions.Count);
            var key = (
                occurrence.Ownership.MachineId,
                occurrence.Ownership.ShiftOccurrenceId);

            if (expectedPublications.TryGetValue(
                key, out var publication))
            {
                Assert.NotNull(occurrence.AcceptedProduction);

                Assert.Equal(
                    publication,
                    occurrence.AcceptedProduction.PublicationId);

                Assert.Equal(
                    expectedQuantities[key],
                    occurrence.AcceptedProduction.AcceptedQuantity);
            }
            else
            {
                Assert.Null(occurrence.AcceptedProduction);
            }

            var latest = Assert.Single(
                occurrence.TargetRevisions,
                revision => revision.RevisionNumber == 2);

            Assert.Equal(125m, latest.TargetQuantity);

            Assert.Equal(
                expectedTargets[
                    (occurrence.Ownership.MachineId,
                     occurrence.Ownership.ShiftOccurrenceId)],
                latest.TargetRevisionId);
        }

        var service = new HistoricalProductionReportingService(reader);

        var report = await service.ReadAsync(
            request, CancellationToken.None);

        Assert.Equal(8, counter.Executions.Length);

        Assert.Equal(30, report.ExpectedMachineDays);
        Assert.Equal(30, report.CoveredMachineDays);
        Assert.Equal(8, report.UnscheduledMachineDays);
        Assert.Equal(15, report.CoveredDays);
        Assert.Equal(66, report.Total.ScheduledOccurrences);

        var incomplete = scenario is "missing" or "unit";

        Assert.Equal(
            incomplete ? 65 : 66,
            report.Total.QualifiedOccurrences);

        Assert.Equal(
            incomplete ? 14 : 15,
            report.QualifiedDays);

        if (incomplete)
        {
            Assert.Equal(
                HistoricalProductionResultStatus.Unavailable,
                report.Total.Status);

            Assert.Equal("IncompleteEvidence", report.Total.Reason);
            Assert.Null(report.Total.PlannedQuantity);
            Assert.Null(report.Total.AcceptedQuantity);
            Assert.Null(report.Total.Shortfall);
            Assert.Null(report.Total.AttainmentPercent);
        }
        else
        {
            var accepted = scenario == "zero" ? 6500L : 6600L;

            Assert.Equal(
                HistoricalProductionResultStatus.Calculated,
                report.Total.Status);

            Assert.Equal("pieces", report.Total.QuantityUnit);
            Assert.Equal(8250m, report.Total.PlannedQuantity);
            Assert.Equal(accepted, report.Total.AcceptedQuantity);
            Assert.Equal(8250m - accepted, report.Total.Shortfall);

            Assert.Equal(
                accepted / 8250m * 100m,
                report.Total.AttainmentPercent);
        }

        foreach (var occurrence in report.MachineDays
                     .SelectMany(row => row.Occurrences))
        {
            var key = (
                occurrence.Ownership.MachineId,
                occurrence.Ownership.ShiftOccurrenceId);

            Assert.Equal(2, occurrence.TargetRevisionNumber);
            Assert.Equal(
                expectedTargets[key],
                occurrence.TargetRevisionId);

            if (expectedPublications.TryGetValue(
                key, out var publication))
            {
                Assert.Equal(
                    publication,
                    occurrence.AcceptedPublicationId);
            }
            else
            {
                Assert.Null(occurrence.AcceptedPublicationId);
            }

            if (key == exceptionalOccurrence && incomplete)
            {
                Assert.Equal(
                    HistoricalProductionResultStatus.Unavailable,
                    occurrence.Result.Status);

                Assert.Equal(
                    scenario == "missing"
                        ? "AcceptedProductionMissing"
                        : "QuantityUnitMismatch",
                    occurrence.Result.Reason);

                Assert.Null(occurrence.Result.AcceptedQuantity);
            }
            else
            {
                Assert.Equal(
                    HistoricalProductionResultStatus.Calculated,
                    occurrence.Result.Status);

                Assert.Equal(
                    expectedQuantities[key],
                    occurrence.Result.AcceptedQuantity);

                Assert.Equal(
                    125m, occurrence.Result.PlannedQuantity);
            }
        }

        await using (var verify = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.SupervisorAcceptedShiftProduction",
            seedConnection))
        {
            Assert.Equal(
                incomplete && scenario == "missing" ? 65L : 66L,
                (long)(await verify.ExecuteScalarAsync())!);
        }

        Assert.Null(counter.ListenerError);
        Assert.Equal(0, counter.PendingCount);

        Assert.All(counter.Executions,
            execution => Assert.False(execution.Failed));
    }


    private static async Task SeedHistoricalPublicationAsync(
        SqlConnection connection,
        Guid publication,
        MachineShiftOccurrenceOwnership ownership,
        long quantity,
        string unit)
    {
        var shift = ownership.ShiftOccurrenceId;

        await using var command = new SqlCommand("""
            INSERT dbo.SupervisorAcceptedShiftProduction
                (PublicationId, MachineId,
                 ShiftScheduleAssignmentId, ShiftId,
                 ShiftStartsAtUtc, ShiftEndsAtUtc,
                 QuantityUnit, AcceptedProducedQuantity,
                 Coverage, AuthorityReference, PublishedAtUtc)
            VALUES
                (@publication, @machine,
                 @assignment, @shift,
                 @start, @end,
                 @unit, @quantity,
                 N'Complete', N'historical-reporting-test', @end);
            """, connection);

        command.Parameters.Add(
            "@publication", System.Data.SqlDbType.UniqueIdentifier)
            .Value = publication;

        command.Parameters.Add(
            "@machine", System.Data.SqlDbType.UniqueIdentifier)
            .Value = ownership.MachineId.Value;

        command.Parameters.Add(
            "@assignment", System.Data.SqlDbType.NVarChar, 200)
            .Value = shift.ShiftScheduleAssignmentId.Value;

        command.Parameters.Add(
            "@shift", System.Data.SqlDbType.NVarChar, 200)
            .Value = shift.ShiftId.Value;

        command.Parameters.Add(
            "@start", System.Data.SqlDbType.DateTimeOffset)
            .Value = shift.StartsAtUtc;

        command.Parameters.Add(
            "@end", System.Data.SqlDbType.DateTimeOffset)
            .Value = shift.EndsAtUtc;

        command.Parameters.Add(
            "@unit", System.Data.SqlDbType.NVarChar, 50)
            .Value = unit;

        command.Parameters.Add(
            "@quantity", System.Data.SqlDbType.BigInt)
            .Value = quantity;

        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }



    [Fact]
    public async Task SnapshotPreservesEvidenceAcrossConcurrentPublication()
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using var writer =
            new SqlConnection(database.ConnectionString);

        await writer.OpenAsync();

        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            writer, TimeSpan.FromMinutes(2), CancellationToken.None);

        await using (var enable = writer.CreateCommand())
        {
            enable.CommandText =
                "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;";

            await enable.ExecuteNonQueryAsync();
        }

        var site = new SiteId("CONCURRENT-PRODUCTION-SITE");
        var date = new DateOnly(2026, 10, 17);

        var source = new HistoricalProductionSource(
            MachineId.New(), site);

        var day = new ProductionDayId(site, date);

        var line = new ProductionLineId("CONCURRENT-LINE");

        var start = new DateTimeOffset(
            date.ToDateTime(TimeOnly.MinValue),
            TimeSpan.Zero);

        var shift = new ShiftOccurrenceId(
            site,
            new ShiftScheduleAssignmentId("CONCURRENT-ASSIGNMENT"),
            new ShiftId("CONCURRENT-SHIFT"),
            start,
            start.AddHours(8));

        var ownership = new MachineShiftOccurrenceOwnership(
            source.MachineId, line, shift, day);

        var rosterStore =
            new SqlServerMachineShiftOccurrenceRosterStore(
                database.ConnectionString);

        await rosterStore.CommitAsync(
            new MachineShiftOccurrenceRosterCommit(
                null,
                new MachineShiftOccurrenceRoster(
                    source.MachineId,
                    line,
                    day,
                    new MachineShiftOccurrenceRosterRevision(1),
                    [ownership])),
            CancellationToken.None);

        var targetStore =
            new SqlServerSupervisorShiftTargetStore(
                database.ConnectionString);

        var target = new SupervisorShiftTargetRevision(
            Guid.NewGuid(),
            source.MachineId.Value,
            shift.ShiftScheduleAssignmentId.Value,
            shift.ShiftId.Value,
            shift.StartsAtUtc,
            shift.EndsAtUtc,
            1,
            125m,
            "pieces",
            null,
            null,
            null,
            null,
            "concurrency-test",
            start);

        Assert.True(await targetStore.AppendAsync(target, null));

        var publication = Guid.NewGuid();

        using var counter =
            new CompletionAuthoritySqlCounter(database.ConnectionString);

        var reader = new SqlServerHistoricalProductionEvidenceReader(
            counter.ConnectionString);

        var request = new HistoricalProductionRequest(
            date, date, [source]);

        var callbackCount = 0;

        using var cancellation =
            new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var original = await reader.ReadAsync(
            request,
            beforeAcceptedRead: async token =>
            {
                callbackCount++;

                token.ThrowIfCancellationRequested();

                Assert.Equal(3, counter.Executions.Length);

                await SeedHistoricalPublicationAsync(
                    writer,
                    publication,
                    ownership,
                    100L,
                    "pieces").WaitAsync(token);
            },
            cancellationToken: cancellation.Token);

        Assert.Equal(1, callbackCount);
        Assert.Equal(4, counter.Executions.Length);

        var originalOccurrence = Assert.Single(
            Assert.Single(original).Occurrences);

        Assert.Equal(
            target.TargetRevisionId,
            Assert.Single(
                originalOccurrence.TargetRevisions).TargetRevisionId);

        Assert.Null(originalOccurrence.AcceptedProduction);

        var originalResult =
            HistoricalProductionOccurrenceCalculator.Calculate(
                originalOccurrence);

        Assert.Equal(
            HistoricalProductionResultStatus.Unavailable,
            originalResult.Result.Status);

        Assert.Equal(
            "AcceptedProductionMissing",
            originalResult.Result.Reason);

        var service = new HistoricalProductionReportingService(reader);

        var current = await service.ReadAsync(
            request, cancellation.Token);

        Assert.Equal(8, counter.Executions.Length);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated,
            current.Total.Status);

        Assert.Equal(125m, current.Total.PlannedQuantity);
        Assert.Equal(100L, current.Total.AcceptedQuantity);
        Assert.Equal(25m, current.Total.Shortfall);
        Assert.Equal(80m, current.Total.AttainmentPercent);

        var currentOccurrence = Assert.Single(
            Assert.Single(current.MachineDays).Occurrences);

        Assert.Equal(
            publication,
            currentOccurrence.AcceptedPublicationId);

        Assert.Equal(
            target.TargetRevisionId,
            currentOccurrence.TargetRevisionId);

        Assert.Equal(0, counter.PendingCount);
        Assert.Null(counter.ListenerError);

        Assert.All(counter.Executions,
            execution => Assert.False(execution.Failed));
    }


    [Fact]
    public async Task SerializableProtectsTargetRevisionDuringReporting()
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using var writer =
            new SqlConnection(database.ConnectionString);

        await writer.OpenAsync();

        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            writer, TimeSpan.FromMinutes(2), CancellationToken.None);

        await using (var enable = writer.CreateCommand())
        {
            enable.CommandText =
                "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION OFF;";

            await enable.ExecuteNonQueryAsync();
        }

        var site = new SiteId("CONCURRENT-PRODUCTION-SITE");
        var date = new DateOnly(2026, 10, 17);

        var source = new HistoricalProductionSource(
            MachineId.New(), site);

        var day = new ProductionDayId(site, date);

        var line = new ProductionLineId("CONCURRENT-LINE");

        var start = new DateTimeOffset(
            date.ToDateTime(TimeOnly.MinValue),
            TimeSpan.Zero);

        var shift = new ShiftOccurrenceId(
            site,
            new ShiftScheduleAssignmentId("CONCURRENT-ASSIGNMENT"),
            new ShiftId("CONCURRENT-SHIFT"),
            start,
            start.AddHours(8));

        var ownership = new MachineShiftOccurrenceOwnership(
            source.MachineId, line, shift, day);

        var rosterStore =
            new SqlServerMachineShiftOccurrenceRosterStore(
                database.ConnectionString);

        await rosterStore.CommitAsync(
            new MachineShiftOccurrenceRosterCommit(
                null,
                new MachineShiftOccurrenceRoster(
                    source.MachineId,
                    line,
                    day,
                    new MachineShiftOccurrenceRosterRevision(1),
                    [ownership])),
            CancellationToken.None);

        var targetStore =
            new SqlServerSupervisorShiftTargetStore(
                database.ConnectionString);

        var target = new SupervisorShiftTargetRevision(
            Guid.NewGuid(),
            source.MachineId.Value,
            shift.ShiftScheduleAssignmentId.Value,
            shift.ShiftId.Value,
            shift.StartsAtUtc,
            shift.EndsAtUtc,
            1,
            125m,
            "pieces",
            null,
            null,
            null,
            null,
            "concurrency-test",
            start);

        Assert.True(await targetStore.AppendAsync(target, null));

        var publication = Guid.NewGuid();

        await SeedHistoricalPublicationAsync(
            writer, publication, ownership, 100L, "pieces");

        var revised = target with
        {
            TargetRevisionId = Guid.NewGuid(),
            RevisionNumber = 2,
            TargetQuantity = 200m,
            RevisionReason = "Concurrent target revision",
            RecordedAtUtc = start.AddMinutes(1)
        };

        using var counter =
            new CompletionAuthoritySqlCounter(database.ConnectionString);

        var reader = new SqlServerHistoricalProductionEvidenceReader(
            counter.ConnectionString);

        var request = new HistoricalProductionRequest(
            date, date, [source]);

        using var cancellation =
            new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var callbackCount = 0;

        var original = await reader.ReadAsync(
            request,
            beforeAcceptedRead: async token =>
            {
                callbackCount++;

                Assert.Equal(3, counter.Executions.Length);

                await using var command = writer.CreateCommand();

                command.CommandText = """
                    SET LOCK_TIMEOUT 2000;

                    INSERT dbo.SupervisorShiftTarget
                        (TargetRevisionId, MachineId,
                         ShiftScheduleAssignmentId, ShiftId,
                         ShiftStartsAtUtc, ShiftEndsAtUtc,
                         RevisionNumber, TargetQuantity,
                         QuantityUnit, RevisionReason,
                         EnteredBy, RecordedAtUtc)
                    VALUES
                        (@revision, @machine,
                         @assignment, @shift,
                         @start, @end,
                         2, 200,
                         N'pieces', N'Concurrent target revision',
                         N'concurrency-test', @recorded);
                    """;

                command.Parameters.Add(
                    "@revision", System.Data.SqlDbType.UniqueIdentifier)
                    .Value = revised.TargetRevisionId;

                command.Parameters.Add(
                    "@machine", System.Data.SqlDbType.UniqueIdentifier)
                    .Value = revised.MachineId;

                command.Parameters.Add(
                    "@assignment", System.Data.SqlDbType.NVarChar, 200)
                    .Value = revised.ShiftScheduleAssignmentId;

                command.Parameters.Add(
                    "@shift", System.Data.SqlDbType.NVarChar, 200)
                    .Value = revised.ShiftId;

                command.Parameters.Add(
                    "@start", System.Data.SqlDbType.DateTimeOffset)
                    .Value = revised.ShiftStartsAtUtc;

                command.Parameters.Add(
                    "@end", System.Data.SqlDbType.DateTimeOffset)
                    .Value = revised.ShiftEndsAtUtc;

                command.Parameters.Add(
                    "@recorded", System.Data.SqlDbType.DateTimeOffset)
                    .Value = revised.RecordedAtUtc;

                var blocked = await Assert.ThrowsAsync<SqlException>(
                    async () => await command.ExecuteNonQueryAsync(token));

                // SQL Server lock request timeout.
                Assert.Equal(1222, blocked.Number);
            },
            cancellationToken: cancellation.Token);

        Assert.Equal(1, callbackCount);
        Assert.Equal(4, counter.Executions.Length);

        var originalOccurrence = Assert.Single(
            Assert.Single(original).Occurrences);

        Assert.Equal(
            target.TargetRevisionId,
            Assert.Single(
                originalOccurrence.TargetRevisions).TargetRevisionId);

        Assert.NotNull(originalOccurrence.AcceptedProduction);

        Assert.Equal(
            publication,
            originalOccurrence.AcceptedProduction.PublicationId);

        var originalResult =
            HistoricalProductionOccurrenceCalculator.Calculate(
                originalOccurrence);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated,
            originalResult.Result.Status);

        Assert.Equal(125m, originalResult.Result.PlannedQuantity);
        Assert.Equal(100L, originalResult.Result.AcceptedQuantity);
        Assert.Equal(80m, originalResult.Result.AttainmentPercent);

        var historyBefore = await targetStore.ListAsync(
            revised.MachineId,
            revised.ShiftScheduleAssignmentId,
            revised.ShiftStartsAtUtc,
            revised.ShiftEndsAtUtc,
            cancellation.Token);

        // The failed insert must not leave a partial revision.
        Assert.Equal(target, Assert.Single(historyBefore));

        // The actual writer must succeed after reporting releases its locks.
        Assert.True(await targetStore.AppendAsync(
            revised,
            target.TargetRevisionId,
            cancellation.Token));

        var service = new HistoricalProductionReportingService(reader);

        var current = await service.ReadAsync(
            request, cancellation.Token);

        Assert.Equal(8, counter.Executions.Length);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated,
            current.Total.Status);

        Assert.Equal(200m, current.Total.PlannedQuantity);
        Assert.Equal(100L, current.Total.AcceptedQuantity);
        Assert.Equal(100m, current.Total.Shortfall);
        Assert.Equal(50m, current.Total.AttainmentPercent);

        var currentOccurrence = Assert.Single(
            Assert.Single(current.MachineDays).Occurrences);

        Assert.Equal(
            revised.TargetRevisionId,
            currentOccurrence.TargetRevisionId);

        Assert.Equal(2, currentOccurrence.TargetRevisionNumber);

        Assert.Equal(
            publication,
            currentOccurrence.AcceptedPublicationId);

        var historyAfter = await targetStore.ListAsync(
            revised.MachineId,
            revised.ShiftScheduleAssignmentId,
            revised.ShiftStartsAtUtc,
            revised.ShiftEndsAtUtc,
            cancellation.Token);

        Assert.Equal(
            new[] { target, revised },
            historyAfter.ToArray());

        Assert.Equal(0, counter.PendingCount);
        Assert.Null(counter.ListenerError);

        Assert.All(counter.Executions,
            execution => Assert.False(execution.Failed));
    }


    [Fact]
    public async Task CancelledBlockedReportingReleasesTransaction()
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using var writer =
            new SqlConnection(database.ConnectionString);

        await writer.OpenAsync();

        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            writer, TimeSpan.FromMinutes(2), CancellationToken.None);

        await using (var enable = writer.CreateCommand())
        {
            enable.CommandText =
                "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION OFF;";

            await enable.ExecuteNonQueryAsync();
        }

        var site = new SiteId("CONCURRENT-PRODUCTION-SITE");
        var date = new DateOnly(2026, 10, 17);

        var source = new HistoricalProductionSource(
            MachineId.New(), site);

        var day = new ProductionDayId(site, date);

        var line = new ProductionLineId("CONCURRENT-LINE");

        var start = new DateTimeOffset(
            date.ToDateTime(TimeOnly.MinValue),
            TimeSpan.Zero);

        var shift = new ShiftOccurrenceId(
            site,
            new ShiftScheduleAssignmentId("CONCURRENT-ASSIGNMENT"),
            new ShiftId("CONCURRENT-SHIFT"),
            start,
            start.AddHours(8));

        var ownership = new MachineShiftOccurrenceOwnership(
            source.MachineId, line, shift, day);

        var rosterStore =
            new SqlServerMachineShiftOccurrenceRosterStore(
                database.ConnectionString);

        await rosterStore.CommitAsync(
            new MachineShiftOccurrenceRosterCommit(
                null,
                new MachineShiftOccurrenceRoster(
                    source.MachineId,
                    line,
                    day,
                    new MachineShiftOccurrenceRosterRevision(1),
                    [ownership])),
            CancellationToken.None);

        var targetStore =
            new SqlServerSupervisorShiftTargetStore(
                database.ConnectionString);

        var target = new SupervisorShiftTargetRevision(
            Guid.NewGuid(),
            source.MachineId.Value,
            shift.ShiftScheduleAssignmentId.Value,
            shift.ShiftId.Value,
            shift.StartsAtUtc,
            shift.EndsAtUtc,
            1,
            125m,
            "pieces",
            null,
            null,
            null,
            null,
            "concurrency-test",
            start);

        Assert.True(await targetStore.AppendAsync(target, null));

        var publication = Guid.NewGuid();

        await SeedHistoricalPublicationAsync(
            writer, publication, ownership, 100L, "pieces");

        var revised = target with
        {
            TargetRevisionId = Guid.NewGuid(),
            RevisionNumber = 2,
            TargetQuantity = 200m,
            RevisionReason = "Revision after cancelled report",
            RecordedAtUtc = start.AddMinutes(1)
        };

        using var counter =
            new CompletionAuthoritySqlCounter(database.ConnectionString);

        var reader = new SqlServerHistoricalProductionEvidenceReader(
            counter.ConnectionString);

        var request = new HistoricalProductionRequest(
            date, date, [source]);

        using var cancellation = new CancellationTokenSource();

        var reached = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        await using var blocker =
            (SqlTransaction)await writer.BeginTransactionAsync();

        // Hold an exclusive table lock on accepted production.
        await using (var command = writer.CreateCommand())
        {
            command.Transaction = blocker;
            command.CommandText = """
                SELECT COUNT_BIG(*)
                FROM dbo.SupervisorAcceptedShiftProduction
                    WITH (TABLOCKX, HOLDLOCK);
                """;

            Assert.Equal(
                1L, (long)(await command.ExecuteScalarAsync())!);
        }

        var reporting = reader.ReadAsync(
            request,
            beforeAcceptedRead: token =>
            {
                token.ThrowIfCancellationRequested();
                Assert.Equal(3, counter.Executions.Length);
                reached.TrySetResult();
                return Task.CompletedTask;
            },
            cancellationToken: cancellation.Token).AsTask();

        try
        {
            await reached.Task.WaitAsync(
                TimeSpan.FromSeconds(20));

            // Wait until the accepted-production SQL command
            // has started but has not completed.
            using var wait =
                new CancellationTokenSource(TimeSpan.FromSeconds(10));

            while (counter.PendingCount == 0)
            {
                Assert.False(reporting.IsCompleted);

                await Task.Delay(25, wait.Token);
            }

            Assert.False(reporting.IsCompleted);
            Assert.Equal(3, counter.Executions.Length);

            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () => await reporting.WaitAsync(
                    TimeSpan.FromSeconds(15)));

            Assert.Equal(0, counter.PendingCount);
            Assert.Null(counter.ListenerError);

            // The publication blocker is still active.
            // The cancelled report must release its target locks.
            using var writeTimeout =
                new CancellationTokenSource(TimeSpan.FromSeconds(10));

            Assert.True(await targetStore.AppendAsync(
                revised,
                target.TargetRevisionId,
                writeTimeout.Token));
        }
        finally
        {
            cancellation.Cancel();

            await blocker.RollbackAsync(CancellationToken.None);

            try
            {
                await reporting.WaitAsync(
                    TimeSpan.FromSeconds(15));
            }
            catch (OperationCanceledException)
            {
                // Expected cancellation.
            }
        }

        var service = new HistoricalProductionReportingService(reader);

        using var recoveryTimeout =
            new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var beforeRecovery = counter.Executions.Length;

        var current = await service.ReadAsync(
            request, recoveryTimeout.Token);

        Assert.Equal(
            4, counter.Executions.Length - beforeRecovery);

        Assert.Equal(
            HistoricalProductionResultStatus.Calculated,
            current.Total.Status);

        Assert.Equal(200m, current.Total.PlannedQuantity);
        Assert.Equal(100L, current.Total.AcceptedQuantity);
        Assert.Equal(50m, current.Total.AttainmentPercent);

        var occurrence = Assert.Single(
            Assert.Single(current.MachineDays).Occurrences);

        Assert.Equal(
            revised.TargetRevisionId,
            occurrence.TargetRevisionId);

        Assert.Equal(
            publication,
            occurrence.AcceptedPublicationId);

        Assert.Equal(0, counter.PendingCount);
        Assert.Null(counter.ListenerError);
    }



    [Fact]
    public async Task OccurrenceLimitRejectsBeforeDownstreamEvidenceReads()
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using var connection =
            new SqlConnection(database.ConnectionString);

        await connection.OpenAsync();

        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection,
            TimeSpan.FromMinutes(2),
            CancellationToken.None);

        var site = new SiteId("OCCURRENCE-LIMIT-SITE");
        var date = new DateOnly(2026, 10, 17);
        var day = new ProductionDayId(site, date);
        var line = new ProductionLineId("LIMIT-LINE");

        var start = new DateTimeOffset(
            date.ToDateTime(TimeOnly.MinValue),
            TimeSpan.Zero);

        var sources = Enumerable.Range(0, 300)
            .Select(_ => new HistoricalProductionSource(
                MachineId.New(), site))
            .ToArray();

        var store =
            new SqlServerMachineShiftOccurrenceRosterStore(
                database.ConnectionString);

        MachineShiftOccurrenceRoster? firstRoster = null;

        foreach (var source in sources)
        {
            var ownerships = Enumerable.Range(0, 3)
                .Select(index =>
                    new MachineShiftOccurrenceOwnership(
                        source.MachineId,
                        line,
                        new ShiftOccurrenceId(
                            site,
                            new ShiftScheduleAssignmentId(
                                $"LIMIT-ASSIGN-{index}"),
                            new ShiftId($"LIMIT-SHIFT-{index}"),
                            start.AddHours(index * 6),
                            start.AddHours((index + 1) * 6)),
                        day))
                .ToArray();

            var roster = new MachineShiftOccurrenceRoster(
                source.MachineId,
                line,
                day,
                new MachineShiftOccurrenceRosterRevision(1),
                ownerships);

            await store.CommitAsync(
                new MachineShiftOccurrenceRosterCommit(
                    null, roster),
                CancellationToken.None);

            firstRoster ??= roster;
        }

        Assert.NotNull(firstRoster);

        using var counter =
            new CompletionAuthoritySqlCounter(
                database.ConnectionString);

        var reader = new SqlServerHistoricalProductionEvidenceReader(
            counter.ConnectionString);

        var request = new HistoricalProductionRequest(
            date, date, sources);

        var service = new HistoricalProductionReportingService(reader);

        var report = await service.ReadAsync(
            request, CancellationToken.None);

        Assert.Equal(300, report.ExpectedMachineDays);
        Assert.Equal(300, report.CoveredMachineDays);
        Assert.Equal(0, report.UnscheduledMachineDays);

        Assert.Equal(900, report.Total.ScheduledOccurrences);
        Assert.Equal(0, report.Total.QualifiedOccurrences);

        Assert.Equal(
            HistoricalProductionResultStatus.Unavailable,
            report.Total.Status);

        Assert.Equal("IncompleteEvidence", report.Total.Reason);
        Assert.Equal(20, counter.Executions.Length);

        var extra = new MachineShiftOccurrenceOwnership(
            firstRoster.MachineId,
            line,
            new ShiftOccurrenceId(
                site,
                new ShiftScheduleAssignmentId("LIMIT-ASSIGN-EXTRA"),
                new ShiftId("LIMIT-SHIFT-EXTRA"),
                start.AddHours(18),
                start.AddHours(24)),
            day);

        var expanded = new MachineShiftOccurrenceRoster(
            firstRoster.MachineId,
            line,
            day,
            new MachineShiftOccurrenceRosterRevision(2),
            firstRoster.Occurrences.Append(extra).ToArray());

        await store.CommitAsync(
            new MachineShiftOccurrenceRosterCommit(
                new MachineShiftOccurrenceRosterRevision(1),
                expanded),
            CancellationToken.None);

        var beforeRejected = counter.Executions.Length;
        var callbackCount = 0;

        var rejected = await Assert.ThrowsAsync<HistoricalProductionSelectionLimitException>(
            async () => await reader.ReadAsync(
                request,
                beforeAcceptedRead: _ =>
                {
                    callbackCount++;
                    return Task.CompletedTask;
                },
                cancellationToken: CancellationToken.None));

        Assert.Contains("900 shift occurrences", rejected.Message);

        Assert.Equal(
            4, counter.Executions.Length - beforeRejected);

        Assert.Equal(0, callbackCount);

        Assert.Equal(0, counter.PendingCount);
        Assert.Null(counter.ListenerError);

        Assert.All(counter.Executions,
            execution => Assert.False(execution.Failed));
    }

}
