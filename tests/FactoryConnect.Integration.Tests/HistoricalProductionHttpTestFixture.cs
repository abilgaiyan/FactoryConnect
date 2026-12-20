using FactoryConnect.Abstractions;
using FactoryConnect.Api.Reporting;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Integration.Tests;

internal sealed class HistoricalProductionHttpTestFixture
    : IHistoricalProductionEvidenceReader
{
    internal static readonly DateOnly BusinessDate =
        new(2026, 12, 1);

    internal static readonly Guid Machine =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    internal static readonly Guid TargetRevision =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    internal static readonly Guid Publication =
        Guid.Parse("33333333-3333-3333-3333-333333333333");

    internal const string Site = "site-a";
    internal const string Line = "line-a";

    internal Func<CancellationToken, Task>? BeforeReadAsync { get; set; }

    internal int Calls { get; private set; }

    internal HistoricalProductionRequest? CapturedRequest
        { get; private set; }

    internal string Scenario { get; set; } = "calculated";

    internal TaskCompletionSource Entered { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal TaskCompletionSource CancellationObserved { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static HistoricalProductionHttpRequest CreateRequest() =>
        new(
            BusinessDate,
            BusinessDate,
            [new HistoricalProductionHttpSource(Machine, Site)]);

    public async ValueTask<IReadOnlyList<HistoricalProductionDayEvidence>>
        ReadAsync(
            HistoricalProductionRequest request,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Calls++;
        CapturedRequest = request;

        if (BeforeReadAsync is not null)
            await BeforeReadAsync(cancellationToken);

        if (Scenario == "selection-limit")
            throw new HistoricalProductionSelectionLimitException(
                nameof(request));

        if (Scenario == "internal-argument-error")
            throw new ArgumentException("Internal reporting failure.");

        if (Scenario == "cancel")
        {
            Entered.TrySetResult();

            try
            {
                await Task.Delay(
                    Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                CancellationObserved.TrySetResult();
                throw;
            }
        }

        if (Scenario == "missing-roster")
        {
            return [];
        }

        var source = request.Sources.Single();

        var day = new ProductionDayId(
            source.SiteId, BusinessDate);

        var line = new ProductionLineId(Line);

        var start = new DateTimeOffset(
            2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

        var end = start.AddHours(8);

        var shift = new ShiftOccurrenceId(
            source.SiteId,
            new ShiftScheduleAssignmentId("assignment"),
            new ShiftId("shift"),
            start,
            end);

        var ownership = new MachineShiftOccurrenceOwnership(
            source.MachineId, line, shift, day);

        var target = new HistoricalProductionTargetEvidence(
            TargetRevision,
            source.MachineId,
            "assignment",
            "shift",
            start,
            end,
            2,
            100m,
            "pieces",
            null,
            null,
            null);

        var accepted = new HistoricalProductionAcceptedEvidence(
            Publication,
            source.MachineId,
            "assignment",
            "shift",
            start,
            end,
            Scenario == "zero" ? 0L : 80L,
            Scenario == "unit-mismatch" ? "kg" : "pieces",
            null,
            null,
            null,
            "Complete");

        HistoricalProductionOccurrenceEvidence occurrence =
            new(
                ownership,
                Scenario == "missing-target" ? [] : [target],
                Scenario == "missing-accepted" ? null : accepted);

        HistoricalProductionOccurrenceEvidence[] occurrences =
            Scenario == "unscheduled" ? [] : [occurrence];

        var roster = new MachineShiftOccurrenceRoster(
            source.MachineId,
            line,
            day,
            new MachineShiftOccurrenceRosterRevision(1),
            occurrences.Select(row => row.Ownership));

        return
        [
            new HistoricalProductionDayEvidence(
                source, day, roster, occurrences)
        ];
    }
}
