using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class HistoricalProductionReportingServiceTests
{
    [Fact]
    public async Task ReproducesHistoricalThirtyMachineDaySelection()
    {
        var fixture = CreateFixture();
        var reader = new EvidenceReader(fixture.Evidence.Reverse().ToArray());
        var service = new HistoricalProductionReportingService(reader);

        var report = await service.ReadAsync(
            fixture.Request, CancellationToken.None);

        Assert.Equal(1, reader.Calls);
        Assert.Equal(30, report.ExpectedMachineDays);
        Assert.Equal(30, report.CoveredMachineDays);
        Assert.Equal(8, report.UnscheduledMachineDays);
        Assert.Equal(15, report.ExpectedDays);
        Assert.Equal(15, report.CoveredDays);
        Assert.Equal(15, report.QualifiedDays);
        Assert.Equal(30, report.MachineDays.Count);
        Assert.Equal(15, report.Daily.Count);

        AssertCalculated(report.Total, 6600, 5280, 66);

        foreach (var day in report.Daily.Take(8))
        {
            Assert.Equal(2, day.ExpectedMachineDays);
            Assert.Equal(2, day.CoveredMachineDays);
            Assert.Equal(1, day.UnscheduledMachineDays);
            AssertCalculated(day.Result, 300, 240, 3);
        }

        foreach (var day in report.Daily.Skip(8))
        {
            Assert.Equal(2, day.ExpectedMachineDays);
            Assert.Equal(2, day.CoveredMachineDays);
            Assert.Equal(0, day.UnscheduledMachineDays);
            AssertCalculated(day.Result, 600, 480, 6);
        }

        Assert.Equal(
            fixture.Request.FromInclusive,
            report.Daily[0].BusinessDate);

        Assert.Equal(
            fixture.Request.ThroughInclusive,
            report.Daily[^1].BusinessDate);

        foreach (var row in report.MachineDays)
        {
            var expected = Assert.Single(
                fixture.Evidence,
                item => item.Source == row.Source &&
                    item.ProductionDayId == row.ProductionDayId);

            Assert.Equal(expected.Roster!.ProductionLineId,
                row.ProductionLineId);

            Assert.Equal(expected.Roster.Revision,
                row.RosterRevision);

            Assert.Equal(expected.Roster.Occurrences.Count,
                row.Occurrences.Count);
        }
    }

    [Fact]
    public async Task MissingMachineDayPreventsPartialPeriodTotal()
    {
        var fixture = CreateFixture();

        var reader = new EvidenceReader(
            fixture.Evidence.Skip(1).ToArray());

        var report = await new HistoricalProductionReportingService(reader)
            .ReadAsync(fixture.Request, CancellationToken.None);

        Assert.Equal(30, report.ExpectedMachineDays);
        Assert.Equal(29, report.CoveredMachineDays);
        Assert.Equal(14, report.CoveredDays);
        Assert.Equal(14, report.QualifiedDays);

        AssertUnavailable(report.Total, "MissingRosterCoverage");

        var missing = Assert.Single(
            report.MachineDays,
            row => row.RosterStatus ==
                HistoricalProductionRosterStatus.Missing);

        Assert.Null(missing.ProductionLineId);
        Assert.Null(missing.RosterRevision);
        Assert.Empty(missing.Occurrences);

        AssertUnavailable(
            report.Daily[0].Result, "MissingRosterCoverage");
    }

    [Fact]
    public async Task ExplicitMissingRosterRemainsUnavailable()
    {
        var fixture = CreateFixture();
        var evidence = fixture.Evidence.ToArray();

        evidence[0] = evidence[0] with
        {
            Roster = null,
            Occurrences = []
        };

        var report = await ReadAsync(fixture, evidence);

        Assert.Equal(29, report.CoveredMachineDays);
        AssertUnavailable(report.Total, "MissingRosterCoverage");
    }

    [Fact]
    public async Task AllExplicitlyUnscheduledRemainsCovered()
    {
        var fixture = CreateFixture();

        var evidence = fixture.Evidence.Select(row =>
            row with
            {
                Roster = new MachineShiftOccurrenceRoster(
                    row.Source.MachineId,
                    row.Roster!.ProductionLineId,
                    row.ProductionDayId,
                    row.Roster.Revision,
                    []),
                Occurrences = []
            }).ToArray();

        var report = await ReadAsync(fixture, evidence);

        Assert.Equal(30, report.CoveredMachineDays);
        Assert.Equal(30, report.UnscheduledMachineDays);
        Assert.Equal(15, report.CoveredDays);
        Assert.Equal(0, report.QualifiedDays);

        Assert.Equal(
            HistoricalProductionResultStatus.Unscheduled,
            report.Total.Status);

        Assert.Null(report.Total.Reason);
        Assert.Null(report.Total.PlannedQuantity);
        Assert.Null(report.Total.AcceptedQuantity);
        Assert.Null(report.Total.AttainmentPercent);
        Assert.Equal(0, report.Total.ScheduledOccurrences);
        Assert.Equal(0, report.Total.QualifiedOccurrences);

        Assert.All(report.Daily, day =>
            Assert.Equal(
                HistoricalProductionResultStatus.Unscheduled,
                day.Result.Status));
    }

    [Theory]
    [InlineData(true, "TargetMissing")]
    [InlineData(false, "AcceptedProductionMissing")]
    public async Task MissingProductionEvidenceDoesNotBecomeUnitMismatch(
        bool missingTarget, string reason)
    {
        var fixture = CreateFixture();
        var evidence = fixture.Evidence.ToArray();
        var occurrences = evidence[0].Occurrences.ToArray();

        occurrences[0] = missingTarget
            ? occurrences[0] with { TargetRevisions = [] }
            : occurrences[0] with { AcceptedProduction = null };

        evidence[0] = evidence[0] with
        {
            Occurrences = occurrences
        };

        var report = await ReadAsync(fixture, evidence);

        Assert.Equal(30, report.CoveredMachineDays);
        Assert.Equal(15, report.CoveredDays);
        Assert.Equal(14, report.QualifiedDays);
        Assert.Equal(66, report.Total.ScheduledOccurrences);
        Assert.Equal(65, report.Total.QualifiedOccurrences);

        AssertUnavailable(report.Total, "IncompleteEvidence");

        var first = report.MachineDays[0];

        AssertUnavailable(first.Result, "IncompleteEvidence");
        AssertUnavailable(first.Occurrences[0].Result, reason);
    }

    [Fact]
    public async Task ExplicitZeroProductionRemainsQualified()
    {
        var fixture = CreateFixture();
        var evidence = fixture.Evidence.ToArray();
        var occurrences = evidence[0].Occurrences.ToArray();

        occurrences[0] = occurrences[0] with
        {
            AcceptedProduction = occurrences[0].AcceptedProduction! with
            {
                AcceptedQuantity = 0
            }
        };

        evidence[0] = evidence[0] with
        {
            Occurrences = occurrences
        };

        var report = await ReadAsync(fixture, evidence);

        AssertCalculated(report.Total, 6600, 5200, 66);
        Assert.Equal(15, report.QualifiedDays);
        Assert.Equal(0L,
            report.MachineDays[0].Occurrences[0].Result.AcceptedQuantity);
    }

    [Fact]
    public async Task RejectsDuplicateMachineDayEvidence()
    {
        var fixture = CreateFixture();

        var evidence = fixture.Evidence
            .Append(fixture.Evidence[0]).ToArray();

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await ReadAsync(fixture, evidence));
    }

    [Fact]
    public async Task RejectsUnexpectedMachineDayEvidence()
    {
        var fixture = CreateFixture();

        var unexpected = fixture.Evidence[0] with
        {
            ProductionDayId = new ProductionDayId(
                fixture.Request.Sources[0].SiteId,
                fixture.Request.FromInclusive.AddDays(-1))
        };

        var evidence = fixture.Evidence.Append(unexpected).ToArray();

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await ReadAsync(fixture, evidence));
    }

    [Fact]
    public async Task RejectsRosterIdentityMismatch()
    {
        var fixture = CreateFixture();
        var evidence = fixture.Evidence.ToArray();

        evidence[0] = evidence[0] with
        {
            Roster = evidence[1].Roster
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await ReadAsync(fixture, evidence));
    }

    [Fact]
    public async Task RejectsOccurrenceEvidenceWithoutRoster()
    {
        var fixture = CreateFixture();
        var evidence = fixture.Evidence.ToArray();

        evidence[0] = evidence[0] with { Roster = null };

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await ReadAsync(fixture, evidence));
    }

    [Fact]
    public async Task RejectsMissingOccurrenceEvidenceRow()
    {
        var fixture = CreateFixture();
        var evidence = fixture.Evidence.ToArray();

        evidence[0] = evidence[0] with
        {
            Occurrences = evidence[0].Occurrences.Skip(1).ToArray()
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await ReadAsync(fixture, evidence));
    }

    [Fact]
    public async Task RejectsDuplicateOccurrenceEvidence()
    {
        var fixture = CreateFixture();
        var evidence = fixture.Evidence.ToArray();
        var occurrences = evidence[0].Occurrences.ToArray();

        occurrences[1] = occurrences[0];

        evidence[0] = evidence[0] with
        {
            Occurrences = occurrences
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await ReadAsync(fixture, evidence));
    }

    [Fact]
    public async Task RejectsOccurrenceOwnershipMismatch()
    {
        var fixture = CreateFixture();
        var evidence = fixture.Evidence.ToArray();
        var occurrences = evidence[0].Occurrences.ToArray();

        var ownership = occurrences[0].Ownership;

        occurrences[0] = occurrences[0] with
        {
            Ownership = new MachineShiftOccurrenceOwnership(
                ownership.MachineId,
                new ProductionLineId("FOREIGN-LINE"),
                ownership.ShiftOccurrenceId,
                evidence[0].ProductionDayId)
        };

        evidence[0] = evidence[0] with
        {
            Occurrences = occurrences
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await ReadAsync(fixture, evidence));
    }

    [Fact]
    public async Task RejectsSameOccurrenceOwnedByTwoProductionDays()
    {
        var fixture = CreateFixture();
        var evidence = fixture.Evidence.ToArray();

        var first = evidence[0];
        var second = evidence[1];

        var conflicting = first.Occurrences.Select(row =>
            row with
            {
                Ownership = new MachineShiftOccurrenceOwnership(
                    row.Ownership.MachineId,
                    second.Roster!.ProductionLineId,
                    row.Ownership.ShiftOccurrenceId,
                    second.ProductionDayId)
            }).ToArray();

        evidence[1] = second with
        {
            Roster = new MachineShiftOccurrenceRoster(
                second.Source.MachineId,
                second.Roster!.ProductionLineId,
                second.ProductionDayId,
                second.Roster.Revision,
                conflicting.Select(row => row.Ownership)),
            Occurrences = conflicting
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await ReadAsync(fixture, evidence));
    }

    [Theory]
    [InlineData("reversed-dates")]
    [InlineData("too-many-days")]
    [InlineData("empty-sources")]
    [InlineData("duplicate-machine")]
    [InlineData("empty-machine")]
    [InlineData("empty-site")]
    [InlineData("too-many-machine-days")]
    public async Task RejectsInvalidSelectionBeforeReadingEvidence(
        string scenario)
    {
        var fixture = CreateFixture();
        var reader = new EvidenceReader(fixture.Evidence);
        var service = new HistoricalProductionReportingService(reader);
        var request = fixture.Request;

        request = scenario switch
        {
            "reversed-dates" => request with
            {
                ThroughInclusive = request.FromInclusive.AddDays(-1)
            },
            "too-many-days" => request with
            {
                ThroughInclusive = request.FromInclusive.AddDays(31)
            },
            "empty-sources" => request with { Sources = [] },
            "duplicate-machine" => request with
            {
                Sources = [request.Sources[0], request.Sources[0]]
            },
            "empty-machine" => request with
            {
                Sources =
                [
                    request.Sources[0] with { MachineId = default }
                ]
            },
            "empty-site" => request with
            {
                Sources =
                [
                    request.Sources[0] with { SiteId = default }
                ]
            },
            "too-many-machine-days" => request with
            {
                Sources = Enumerable.Range(0, 21)
                    .Select(_ => new HistoricalProductionSource(
                        new MachineId(Guid.NewGuid()),
                        request.Sources[0].SiteId))
                    .ToArray()
            },
            _ => throw new ArgumentException(
                "Unknown scenario.", nameof(scenario))
        };

        await Assert.ThrowsAsync<ArgumentException>(
            async () => await service.ReadAsync(
                request, CancellationToken.None));

        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public async Task CancellationPreventsEvidenceRetrieval()
    {
        var fixture = CreateFixture();
        var reader = new EvidenceReader(fixture.Evidence);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await new HistoricalProductionReportingService(reader)
                .ReadAsync(fixture.Request, cancellation.Token));

        Assert.Equal(0, reader.Calls);
    }

    private static async Task<HistoricalProductionReport> ReadAsync(
        Fixture fixture,
        IReadOnlyList<HistoricalProductionDayEvidence> evidence)
    {
        var reader = new EvidenceReader(evidence);
        var service = new HistoricalProductionReportingService(reader);

        return await service.ReadAsync(
            fixture.Request, CancellationToken.None);
    }

    private static Fixture CreateFixture()
    {
        var site = new SiteId("SITE-A");
        var first = new DateOnly(2026, 10, 17);
        var last = first.AddDays(14);

        HistoricalProductionSource[] sources =
        [
            new(new MachineId(Guid.Parse(
                "11111111-1111-1111-1111-111111111111")), site),
            new(new MachineId(Guid.Parse(
                "22222222-2222-2222-2222-222222222222")), site)
        ];

        var evidence = new List<HistoricalProductionDayEvidence>();

        for (var machineIndex = 0;
             machineIndex < sources.Length;
             machineIndex++)
        {
            var source = sources[machineIndex];

            var line = new ProductionLineId(
                machineIndex == 0 ? "LINE-A" : "LINE-B");

            for (var offset = 0; offset < 15; offset++)
            {
                var date = first.AddDays(offset);
                var day = new ProductionDayId(site, date);

                var unscheduled = machineIndex == 1 && offset < 8;

                var revision = new MachineShiftOccurrenceRosterRevision(
                    machineIndex == 0 && offset >= 5 ? 2UL : 1UL);

                var occurrences =
                    new List<HistoricalProductionOccurrenceEvidence>();

                if (!unscheduled)
                {
                    for (var shiftIndex = 0; shiftIndex < 3; shiftIndex++)
                    {
                        var start = new DateTimeOffset(
                            date.ToDateTime(TimeOnly.MinValue),
                            TimeSpan.Zero).AddHours(shiftIndex * 8);

                        var end = start.AddHours(8);
                        var shiftId = $"SHIFT-{shiftIndex + 1}";
                        var assignment = $"ASSIGNMENT-{machineIndex + 1}";

                        var shift = new ShiftOccurrenceId(
                            site,
                            new ShiftScheduleAssignmentId(assignment),
                            new ShiftId(shiftId),
                            start,
                            end);

                        var ownership = new MachineShiftOccurrenceOwnership(
                            source.MachineId, line, shift, day);

                        var target = new HistoricalProductionTargetEvidence(
                            Guid.NewGuid(),
                            source.MachineId,
                            assignment,
                            shiftId,
                            start,
                            end,
                            1,
                            100,
                            "pieces",
                            null,
                            null,
                            null);

                        var accepted = new HistoricalProductionAcceptedEvidence(
                            Guid.NewGuid(),
                            source.MachineId,
                            assignment,
                            shiftId,
                            start,
                            end,
                            80,
                            "pieces",
                            null,
                            null,
                            null,
                            "Complete");

                        occurrences.Add(
                            new HistoricalProductionOccurrenceEvidence(
                                ownership, [target], accepted));
                    }
                }

                var roster = new MachineShiftOccurrenceRoster(
                    source.MachineId,
                    line,
                    day,
                    revision,
                    occurrences.Select(row => row.Ownership));

                evidence.Add(new HistoricalProductionDayEvidence(
                    source, day, roster, occurrences.ToArray()));
            }
        }

        return new Fixture(
            new HistoricalProductionRequest(first, last, sources),
            evidence.ToArray());
    }

    private static void AssertCalculated(
        HistoricalProductionResult result,
        decimal planned,
        long accepted,
        int occurrences)
    {
        Assert.Equal(
            HistoricalProductionResultStatus.Calculated,
            result.Status);

        Assert.Null(result.Reason);
        Assert.Equal("pieces", result.QuantityUnit);
        Assert.Equal(planned, result.PlannedQuantity);
        Assert.Equal(accepted, result.AcceptedQuantity);
        Assert.Equal(Math.Max(0m, planned - accepted), result.Shortfall);
        Assert.Equal(accepted / planned * 100m, result.AttainmentPercent);
        Assert.Equal(occurrences, result.ScheduledOccurrences);
        Assert.Equal(occurrences, result.QualifiedOccurrences);
    }

    private static void AssertUnavailable(
        HistoricalProductionResult result, string reason)
    {
        Assert.Equal(
            HistoricalProductionResultStatus.Unavailable,
            result.Status);

        Assert.Equal(reason, result.Reason);
        Assert.Null(result.QuantityUnit);
        Assert.Null(result.PlannedQuantity);
        Assert.Null(result.AcceptedQuantity);
        Assert.Null(result.Shortfall);
        Assert.Null(result.AttainmentPercent);
    }

    private sealed record Fixture(
        HistoricalProductionRequest Request,
        IReadOnlyList<HistoricalProductionDayEvidence> Evidence);

    private sealed class EvidenceReader(
        IReadOnlyList<HistoricalProductionDayEvidence> evidence)
        : IHistoricalProductionEvidenceReader
    {
        public int Calls { get; private set; }

        public ValueTask<IReadOnlyList<HistoricalProductionDayEvidence>>
            ReadAsync(
                HistoricalProductionRequest request,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;

            return ValueTask.FromResult(evidence);
        }
    }
}
