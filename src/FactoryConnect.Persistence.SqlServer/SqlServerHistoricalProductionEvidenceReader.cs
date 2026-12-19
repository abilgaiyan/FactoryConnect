using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed class SqlServerHistoricalProductionEvidenceReader
    : IHistoricalProductionEvidenceReader
{
    private readonly string _connectionString;

    public SqlServerHistoricalProductionEvidenceReader(
        string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public ValueTask<IReadOnlyList<HistoricalProductionDayEvidence>>
        ReadAsync(
            HistoricalProductionRequest request,
            CancellationToken cancellationToken) =>
        ReadAsync(request, null, cancellationToken);

    internal async ValueTask<IReadOnlyList<HistoricalProductionDayEvidence>>
        ReadAsync(
            HistoricalProductionRequest request,
            Func<CancellationToken, Task>? beforeAcceptedRead,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Sources);
        cancellationToken.ThrowIfCancellationRequested();

        var sources = request.Sources.ToArray();

        var dayCount = request.ThroughInclusive.DayNumber -
            request.FromInclusive.DayNumber + 1;

        if (dayCount is < 1 or > 31 ||
            sources.Length == 0 ||
            sources.Length > 300 / dayCount)
            throw new ArgumentException(
                "Invalid historical production selection.",
                nameof(request));

        var machines = new HashSet<MachineId>();

        foreach (var source in sources)
        {
            if (source is null ||
                source.MachineId.IsEmpty ||
                string.IsNullOrWhiteSpace(source.SiteId.Value) ||
                !machines.Add(source.MachineId))
                throw new ArgumentException(
                    "Invalid historical production source.",
                    nameof(request));
        }

        var selections = sources.SelectMany(source =>
            Enumerable.Range(0, dayCount).Select(offset =>
                (Source: source,
                 Day: new ProductionDayId(
                     source.SiteId,
                     request.FromInclusive.AddDays(offset)))))
            .ToArray();

        try
        {
            await using var connection =
                new SqlConnection(_connectionString);

            await connection.OpenAsync(cancellationToken);

            var isolation = await ResolveIsolationAsync(
                connection, cancellationToken);

            await using var transaction =
                (SqlTransaction)await connection.BeginTransactionAsync(
                    isolation, cancellationToken);

            var evidence = await ReadCoreAsync(
                connection,
                transaction,
                selections,
                beforeAcceptedRead,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            await transaction.CommitAsync(cancellationToken);

            return evidence;
        }
        catch (SqlException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(
                "Historical production evidence read was cancelled.",
                exception,
                cancellationToken);
        }
    }

    private static async Task<IsolationLevel> ResolveIsolationAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();

        command.CommandText = """
            SELECT CAST(snapshot_isolation_state AS int)
            FROM sys.databases
            WHERE database_id = DB_ID();
            """;

        var state = await command.ExecuteScalarAsync(
            cancellationToken);

        return state switch
        {
            1 => IsolationLevel.Snapshot,
            0 => IsolationLevel.Serializable,
            _ => throw new InvalidOperationException(
                "Database snapshot isolation state is unavailable or transitioning.")
        };
    }

    private static async Task<IReadOnlyList<HistoricalProductionDayEvidence>>
        ReadCoreAsync(
            SqlConnection connection,
            SqlTransaction transaction,
            (HistoricalProductionSource Source, ProductionDayId Day)[] selections,
            Func<CancellationToken, Task>? beforeAcceptedRead,
            CancellationToken cancellationToken)
    {
        var rosterRequests = selections.Select(selection =>
            (selection.Source.MachineId, selection.Day))
            .ToArray();

        var rosters =
            await SqlServerMachineShiftOccurrenceRosterStore.ReadManyAsync(
                connection,
                transaction,
                rosterRequests,
                cancellationToken);

        if (rosters.Count != selections.Length)
            throw new InvalidOperationException(
                "Historical production roster batch alignment failed.");

        var ownerships =
            new List<MachineShiftOccurrenceOwnership>();

        var seen = new HashSet<(MachineId, ShiftOccurrenceId)>();

        for (var index = 0; index < rosters.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var roster = rosters[index];

            if (roster is null)
                continue;

            var selection = selections[index];

            if (roster.MachineId != selection.Source.MachineId ||
                roster.ProductionDayId != selection.Day)
                throw new InvalidOperationException(
                    "Historical production roster identity mismatch.");

            foreach (var ownership in roster.Occurrences)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!seen.Add(
                    (ownership.MachineId, ownership.ShiftOccurrenceId)))
                    throw new InvalidOperationException(
                        "Conflicting historical occurrence ownership.");

                ownerships.Add(ownership);

                if (ownerships.Count > 900)
                    throw new ArgumentException(
                        "Select at most 900 shift occurrences.",
                        nameof(selections));
            }
        }

        var targetRequests = ownerships.Select(ownership =>
        {
            var shift = ownership.ShiftOccurrenceId;

            return (
                ownership.MachineId.Value,
                shift.ShiftScheduleAssignmentId.Value,
                shift.StartsAtUtc,
                shift.EndsAtUtc);
        }).ToArray();

        var acceptedRequests = ownerships.Select(ownership =>
        {
            var shift = ownership.ShiftOccurrenceId;

            return (
                ownership.MachineId.Value,
                shift.ShiftScheduleAssignmentId.Value,
                shift.ShiftId.Value,
                shift.StartsAtUtc,
                shift.EndsAtUtc);
        }).ToArray();

        var targets =
            await SqlServerSupervisorShiftTargetStore.ListManyAsync(
                connection,
                transaction,
                targetRequests,
                cancellationToken);

        if (beforeAcceptedRead is not null)
            await beforeAcceptedRead(cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        var accepted =
            await SqlServerAcceptedShiftProductionReader.ReadManyAsync(
                connection,
                transaction,
                acceptedRequests,
                cancellationToken);

        if (targets.Count != ownerships.Count ||
            accepted.Count != ownerships.Count)
            throw new InvalidOperationException(
                "Historical production evidence batch alignment failed.");

        var result =
            new HistoricalProductionDayEvidence[selections.Length];

        var occurrenceIndex = 0;

        for (var index = 0; index < selections.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var selection = selections[index];
            var roster = rosters[index];

            var occurrences =
                new List<HistoricalProductionOccurrenceEvidence>();

            if (roster is not null)
            {
                foreach (var ownership in roster.Occurrences)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var revisions = targets[occurrenceIndex]
                        .Select(MapTarget)
                        .ToArray();

                    var publication = accepted[occurrenceIndex];

                    occurrences.Add(
                        new HistoricalProductionOccurrenceEvidence(
                            ownership,
                            revisions,
                            publication is null
                                ? null
                                : MapAccepted(publication)));

                    occurrenceIndex++;
                }
            }

            result[index] = new HistoricalProductionDayEvidence(
                selection.Source,
                selection.Day,
                roster,
                occurrences.ToArray());
        }

        if (occurrenceIndex != ownerships.Count)
            throw new InvalidOperationException(
                "Historical production occurrence materialization failed.");

        return result;
    }

    private static HistoricalProductionTargetEvidence MapTarget(
        SupervisorShiftTargetRevision target) =>
        new(
            target.TargetRevisionId,
            new MachineId(target.MachineId),
            target.ShiftScheduleAssignmentId,
            target.ShiftId,
            target.ShiftStartsAtUtc,
            target.ShiftEndsAtUtc,
            target.RevisionNumber,
            target.TargetQuantity,
            target.QuantityUnit,
            target.ProductionOrder,
            target.PartNumber,
            target.Operation);

    private static HistoricalProductionAcceptedEvidence MapAccepted(
        AcceptedShiftProductionRead accepted) =>
        new(
            accepted.PublicationId,
            new MachineId(accepted.MachineId),
            accepted.ShiftScheduleAssignmentId,
            accepted.ShiftId,
            accepted.ShiftStartsAtUtc,
            accepted.ShiftEndsAtUtc,
            accepted.AcceptedProducedQuantity,
            accepted.QuantityUnit,
            accepted.ProductionOrder,
            accepted.PartNumber,
            accepted.Operation,
            accepted.Coverage);
}
