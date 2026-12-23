using FactoryConnect.Core.Metrics;
using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Core;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

internal sealed partial class SqlServerMetricAggregationStore
{
    public ValueTask<OperationalMetricComponentSnapshot> ReadAtRevisionAsync(
        OperationalMetricComponentSnapshotRequest request,
        MetricAggregationCheckpoint requiredRevision,
        CancellationToken cancellationToken) =>
        ReadHistoricalSnapshotAsync(request, requiredRevision, false, cancellationToken);

    // Qualification only: period equivalence does not prove integrity of excluded history.
    // Production retains full-cut validation until a durable integrity authority is established.
    internal ValueTask<OperationalMetricComponentSnapshot> ReadPeriodScopedSnapshotForQualificationAsync(
        OperationalMetricComponentSnapshotRequest request,
        MetricAggregationCheckpoint requiredRevision,
        CancellationToken cancellationToken) =>
        ReadHistoricalSnapshotAsync(request, requiredRevision, true, cancellationToken);

    // Qualification only: an empty roster must not conceal any committed day fact,
    // including facts that are not operands of the built-in OEE definitions.
    internal async Task RequireEmptyDayAtRevisionAsync(ProductionDayId day,
        MetricAggregationCheckpoint revision, CancellationToken cancellationToken)
    {
        var key = new OperationalMetricEvaluationKey(revision.StreamId.MachineId,
            new OperationalMetricPeriodId.ProductionDay(day), BuiltInOperationalMetricDefinitions.OeeId,
            OperationalMetricEvaluationContextKey.Unpartitioned);
        await ReadHistoricalSnapshotAsync(new OperationalMetricComponentSnapshotRequest(key, revision.ProcessorId, []),
            revision, false, cancellationToken, requireEmptyPeriod: true);
    }

    private async ValueTask<OperationalMetricComponentSnapshot> ReadHistoricalSnapshotAsync(
        OperationalMetricComponentSnapshotRequest request,
        MetricAggregationCheckpoint requiredRevision,
        bool periodScoped,
        CancellationToken cancellationToken,
        bool requireEmptyPeriod = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(requiredRevision);

        if (requiredRevision.ProcessorId != request.ProcessorId ||
            requiredRevision.StreamId.MachineId != request.EvaluationKey.MachineId)
        {
            throw new ArgumentException(
                "Required aggregation revision must belong to the snapshot processor and machine stream.",
                nameof(requiredRevision));
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        var processor = await FindProcessorAsync(
            connection, transaction: null, requiredRevision.ProcessorId, cancellationToken);
        if (processor is null)
        {
            throw HistoricalRevisionUnavailable();
        }

        await ValidateProcessorStreamAsync(
            connection, processor.Value.StreamRowId, requiredRevision.StreamId, cancellationToken);

        if (!await RevisionExistsAsync(
                connection,
                transaction: null,
                processor.Value.RowId,
                requiredRevision.Position,
                cancellationToken))
        {
            throw HistoricalRevisionUnavailable();
        }

        var accumulator = new MetricInputContributionAggregator.OrderedAccumulator(requiredRevision.StreamId);
        var inputs = await ReadHistoricalContributionsAsync(
            connection,
            processor.Value.RowId,
            processor.Value.StreamRowId,
            requiredRevision.Position,
            cancellationToken,
            exactShift: periodScoped && request.EvaluationKey.PeriodId is OperationalMetricPeriodId.Shift shift ? shift.ShiftOccurrenceId : null,
            exactDay: periodScoped && request.EvaluationKey.PeriodId is OperationalMetricPeriodId.ProductionDay day ? day.ProductionDayId : null,
            retainInput: input =>
            {
                if (input.Position.Value == 0 || input.Position > requiredRevision.Position)
                    throw new InvalidDataException("Contribution outside the committed cut.");
                var belongs = BelongsToPeriod(input, request.EvaluationKey.PeriodId);
                if (!periodScoped || belongs)
                    accumulator.Append(input);
                return belongs;
            });
        if (requireEmptyPeriod && inputs.Count != 0)
            throw new InvalidOperationException("An empty roster cannot conceal committed production-day contributions.");
        // The immutable cut is fully materialized; return the connection to the pool
        // before reference-time resolution opens its own SQL connections.
        await connection.CloseAsync();
        return await AvailabilityScopeConflictEvidenceBuilder.BuildFromValidatedCutAsync(
            request, requiredRevision, inputs, accumulator.Complete(
                includeShift: key => request.EvaluationKey.PeriodId is OperationalMetricPeriodId.Shift shift &&
                    key.ShiftOccurrenceId == shift.ShiftOccurrenceId,
                includeDay: key => request.EvaluationKey.PeriodId is OperationalMetricPeriodId.ProductionDay day &&
                    key.ProductionDayId == day.ProductionDayId), BuildComponentsAsync);

        async Task<IReadOnlyList<OperationalMetricComponent>> BuildComponentsAsync(MetricAggregateContributionSet contributionSet)
        {
            var components = new List<OperationalMetricComponent>(request.Operands.Count);

            var periodAggregates = IndexHistoricalAggregates(contributionSet, request.EvaluationKey);
            // Resolve each component once, even when several operands use it.
            var aggregates = new Dictionary<string, (MetricAggregateValue? Value, string Key)>(StringComparer.Ordinal);
            foreach (var operand in request.Operands)
            {
                var source = (OperationalMetricOperandSource.Component)operand.Source;
                MetricAggregateValue? aggregate;
                string aggregateKey;

                if (aggregates.TryGetValue(source.ComponentKey, out var cached))
                {
                    (aggregate, aggregateKey) = cached;
                }
                else if (string.Equals(
                        source.ComponentKey,
                        MetricInputKeys.ProductionReferenceTime,
                        StringComparison.Ordinal))
                {
                    aggregate = await ReadCompletedReferenceTimeAggregateAsync(
                        request,
                        requiredRevision,
                        inputs,
                        cancellationToken);
                    aggregateKey = source.ComponentKey;
                }
                else
                {
                    aggregateKey = OperationalMetricComponentKeyMapping.AggregateKey(source.ComponentKey);
                    aggregate = periodAggregates.GetValueOrDefault(aggregateKey);
                    if (aggregate is null && aggregateKey != source.ComponentKey)
                    {
                        aggregate = periodAggregates.GetValueOrDefault(source.ComponentKey);
                        aggregateKey = source.ComponentKey;
                    }
                }

                aggregates[source.ComponentKey] = (aggregate, aggregateKey);
                if (aggregate is null)
                {
                    continue;
                }

                components.Add(new OperationalMetricComponent(
                    operand.OperandName,
                    new OperationalMetricAggregateSourceIdentity(
                        request.ProcessorId,
                        request.EvaluationKey.MachineId,
                        request.EvaluationKey.PeriodId,
                        aggregateKey),
                    operand.RequiredDimension,
                    aggregate));
            }

            return components;
        }
    }

    private async Task<MetricAggregateValue?> ReadCompletedReferenceTimeAggregateAsync(
        OperationalMetricComponentSnapshotRequest request,
        MetricAggregationCheckpoint requiredRevision,
        IReadOnlyList<PositionedMetricInputFact> inputs,
        CancellationToken cancellationToken)
    {
        var transitionStore = new SqlServerProductionReferenceTimePublicationTransitionStore(
            _connectionString);
        var transition = await transitionStore.ReadAsync(
            requiredRevision.ProcessorId,
            requiredRevision.Position,
            cancellationToken);
        if (transition is not { IsCompleted: true, CompletedReferenceTimeRevision: not null })
        {
            // Reference-time outcomes that are individually durable but belong to a
            // pending transition are deliberately invisible to operational metrics.
            return null;
        }

        var sourceCut = BuildProductionQuantitySourceCut(
            requiredRevision,
            request.EvaluationKey.MachineId,
            request.EvaluationKey.PeriodId,
            inputs);
        var producedSources = sourceCut.Sources
            .Select(static source => source.Evidence.Id)
            .ToArray();
        if (producedSources.Length == 0)
        {
            return null;
        }

        var sourceSet = producedSources.ToHashSet();
        var outcomeStore = new SqlServerProductionReferenceTimeOutcomeStore(_connectionString);
        var published = await outcomeStore.ReadAtRevisionAsync(
            requiredRevision.ProcessorId,
            transition.CompletedReferenceTimeRevision.Value,
            cancellationToken,
            producedSources);
        var outcomes = published
            .Where(outcome => sourceSet.Contains(outcome.SourceQuantityEvidenceId))
            .Select(static outcome => outcome.Resolution)
            .ToArray();

        var sourcesById = sourceCut.Sources.ToDictionary(static source => source.Evidence.Id);
        foreach (var outcome in outcomes)
        {
            var source = sourcesById[outcome.SourceQuantityEvidenceId];
            var evidence = source.Evidence;
            if (outcome.CompanyId != evidence.CompanyId ||
                outcome.SiteId != evidence.SiteId ||
                outcome.MachineId != evidence.MachineId ||
                outcome.PartId != evidence.PartId ||
                outcome.OperationId != evidence.OperationId ||
                outcome.ShiftOccurrenceId != source.ShiftOccurrenceId ||
                outcome.ProductionDayId != source.ProductionDayId ||
                outcome.OccurredAtUtc != evidence.OccurredAtUtc ||
                outcome.ProducedUnits != evidence.PartCountIncrement)
            {
                throw new InvalidDataException(
                    "Completed reference-time outcome does not match its exact aggregated produced source.");
            }
        }

        var (shiftOccurrenceId, productionDayId) = request.EvaluationKey.PeriodId switch
        {
            OperationalMetricPeriodId.Shift shift =>
                ((ShiftOccurrenceId?)shift.ShiftOccurrenceId, (ProductionDayId?)null),
            OperationalMetricPeriodId.ProductionDay day =>
                ((ShiftOccurrenceId?)null, (ProductionDayId?)day.ProductionDayId),
            _ => throw new InvalidOperationException("Unsupported operational metric period type."),
        };

        var idealSeconds = ProductionReferenceTimeCompleteness.SumIdealDurationSeconds(
            producedSources,
            outcomes,
            request.EvaluationKey.MachineId,
            shiftOccurrenceId,
            productionDayId);
        if (idealSeconds is null)
        {
            // Missing, ambiguous, or otherwise unresolved sources make the operand
            // unavailable. Never sum only the resolved subset.
            return null;
        }

        return new MetricAggregateValue(
            idealSeconds.Value,
            MetricInputFactUnits.Seconds,
            outcomes.LongLength,
            outcomes.Min(static outcome => outcome.OccurredAtUtc),
            outcomes.Max(static outcome => outcome.OccurredAtUtc));
    }

    private static InvalidOperationException HistoricalRevisionUnavailable() =>
        new("Requested historical aggregation revision is not available.");

    private static Dictionary<string, MetricAggregateValue> IndexHistoricalAggregates(
        MetricAggregateContributionSet contributionSet,
        OperationalMetricEvaluationKey evaluationKey) =>
        evaluationKey.PeriodId switch
        {
            OperationalMetricPeriodId.Shift shift => contributionSet.ShiftContributions
                .Where(contribution => contribution.Key.MachineId == evaluationKey.MachineId &&
                    contribution.Key.ShiftOccurrenceId == shift.ShiftOccurrenceId)
                .ToDictionary(contribution => contribution.Key.MetricInputKey,
                    contribution => contribution.Value, StringComparer.Ordinal),
            OperationalMetricPeriodId.ProductionDay day => contributionSet.ProductionDayContributions
                .Where(contribution => contribution.Key.MachineId == evaluationKey.MachineId &&
                    contribution.Key.ProductionDayId == day.ProductionDayId)
                .ToDictionary(contribution => contribution.Key.MetricInputKey,
                    contribution => contribution.Value, StringComparer.Ordinal),
            _ => throw new InvalidOperationException("Unsupported operational metric period type."),
        };

    private static async Task<IReadOnlyList<PositionedMetricInputFact>> ReadHistoricalContributionsAsync(
        SqlConnection connection,
        long processorRowId,
        long streamRowId,
        MetricInputPosition throughPosition,
        CancellationToken cancellationToken,
        SqlTransaction? transaction = null,
        MachineId? quantityMachine = null,
        MetricInputPosition? previousQuantityPosition = null,
        ShiftOccurrenceId? exactShift = null,
        Func<PositionedMetricInputFact, bool>? retainInput = null,
        ProductionDayId? exactDay = null,
        ShiftOccurrenceId[]? exactShifts = null,
        bool plannedDurationOnly = false)
    {
        if (exactShifts is not null && (exactShift is not null || exactDay is not null ||
            exactShifts.Length > 128))
            throw new ArgumentException("Invalid exact shift batch.", nameof(exactShifts));
        if (plannedDurationOnly &&
            (exactShifts is null || quantityMachine is not null))
            throw new ArgumentException(
                "Duration filtering requires an exact shift batch.");

        if (exactShifts is { Length: 0 })
            return [];
        cancellationToken.ThrowIfCancellationRequested();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Bound each SQL result and sort grant; preserve the exact immutable revision cut.
        const int batchSize = 2048;
        using var shiftRows = new DataTable();
        if (exactShifts is not null)
        {
            shiftRows.Columns.Add("SiteId", typeof(string)).MaxLength = 256;
            shiftRows.Columns.Add("ScheduleAssignmentId", typeof(string)).MaxLength = 256;
            shiftRows.Columns.Add("ShiftId", typeof(string)).MaxLength = 256;
            shiftRows.Columns.Add("StartsAtUtc", typeof(DateTimeOffset));
            shiftRows.Columns.Add("EndsAtUtc", typeof(DateTimeOffset));
            foreach (DataColumn column in shiftRows.Columns)
                column.AllowDBNull = false;
            foreach (var item in exactShifts)
                shiftRows.Rows.Add(item.SiteId.Value, item.ShiftScheduleAssignmentId.Value,
                    item.ShiftId.Value, item.StartsAtUtc, item.EndsAtUtc);
            var shiftsParameter = command.Parameters.Add("@ExactShifts", SqlDbType.Structured);
            shiftsParameter.TypeName = "dbo.ExactShiftRequest";
            shiftsParameter.Value = shiftRows;
        }
        const string evidenceProjection =
            "s.MachineId, s.StreamKey, f.Position, f.FactId, f.MetricInputKey, " +
            "f.MetricValue, f.Unit, f.StartsAtUtc, f.EndsAtUtc, f.CompanyId, f.SiteId, " +
            "f.ProductionLineId, f.MachineId, f.ShiftId, f.ShiftScheduleAssignmentId, " +
            "f.ProductionContextAssignmentId, f.ProductionOrderId, f.OperationId, f.PartId, " +
            "f.OperatorId, f.IsPlannedProductionTime, f.PlannedProductionScheduleAssignmentId, " +
            "f.SourceContextualizedActivityIntervalId, f.SourceEligibilityIntervalId, " +
            "f.SourceQuantityEvidenceId, f.OccurrenceSiteId, f.OccurrenceShiftScheduleAssignmentId, " +
            "f.OccurrenceShiftId, f.OccurrenceStartsAtUtc, f.OccurrenceEndsAtUtc, " +
            "f.ProductionDaySiteId, f.ProductionBusinessDate ";
        var qualifyingRows =
            "FROM dbo.MetricAggregationContribution c " +
            "JOIN dbo.MetricInputFact f ON f.MetricInputFactRowId = c.MetricInputFactRowId " +
            "JOIN dbo.MetricInputStream s ON s.MetricInputStreamRowId = f.MetricInputStreamRowId " +
            "WHERE c.MetricAggregationProcessorRowId = @ProcessorRowId " +
            "AND c.MetricInputStreamRowId = @StreamRowId AND c.Position <= @ThroughPosition " +
            "AND c.Position > @AfterPosition " +
            (plannedDurationOnly ?
                "AND f.IsPlannedProductionTime = 1 " +
                "AND f.MetricInputKey IN (@DurationPlanned, " +
                "@DurationRunning, @DurationIdle, @DurationStopped, " +
                "@DurationAlarm, @DurationOffline) " : "") +
            (quantityMachine is null ? "" :
                "AND f.MachineId = @QuantityMachine AND f.SourceQuantityEvidenceId IS NOT NULL " +
                "AND f.MetricInputKey IN (@ProducedKey, @GoodKey, @RejectedKey) " +
                "" +
                (previousQuantityPosition is null ? "" :
                "AND EXISTS (SELECT 1 FROM dbo.MetricAggregationContribution qc " +
                "JOIN dbo.MetricInputFact qf ON qf.MetricInputFactRowId = qc.MetricInputFactRowId " +
                "WHERE qc.MetricAggregationProcessorRowId = @ProcessorRowId " +
                "AND qc.MetricInputStreamRowId = @StreamRowId AND qc.Position <= @ThroughPosition " +
                "AND qc.Position > @PreviousQuantityPosition AND qf.MachineId = @QuantityMachine " +
                "AND qf.MetricInputKey = @ProducedKey " +
                "AND qf.SourceQuantityEvidenceId = f.SourceQuantityEvidenceId) ")) +
            (exactShift is null ? "" :
                "AND f.OccurrenceSiteId = @ShiftSite AND f.OccurrenceShiftScheduleAssignmentId = @ShiftAssignment " +
                "AND f.OccurrenceShiftId = @ShiftId AND f.OccurrenceStartsAtUtc = @ShiftStart " +
                "AND f.OccurrenceEndsAtUtc = @ShiftEnd ") +
            (exactDay is null ? "" :
                "AND f.ProductionDaySiteId = @DaySite AND f.ProductionBusinessDate = @DayDate ") +
            (exactShifts is null ? "" :
                "AND EXISTS (SELECT 1 FROM @ExactShifts sh " +
                "WHERE sh.SiteId = f.OccurrenceSiteId " +
                "AND sh.ScheduleAssignmentId = f.OccurrenceShiftScheduleAssignmentId " +
                "AND sh.ShiftId = f.OccurrenceShiftId " +
                "AND sh.StartsAtUtc = f.OccurrenceStartsAtUtc " +
                "AND sh.EndsAtUtc = f.OccurrenceEndsAtUtc) ");
        var materializePage = exactShifts is not null && quantityMachine is null;
        if (materializePage)
        {
            command.CommandType = CommandType.StoredProcedure;
            command.CommandText = "dbo.ReadHistoricalShiftEvidence";
            command.Parameters.Add("@PlannedDurationOnly", SqlDbType.Bit).Value = plannedDurationOnly;
        }
        else
        {
            command.CommandText =
                "SELECT TOP (@BatchSize) " + evidenceProjection + qualifyingRows +
                "ORDER BY c.Position ASC;";
        }
        if (exactDay is { } day)
        {
            command.Parameters.Add("@DaySite", SqlDbType.NVarChar, -1).Value = day.SiteId.Value;
            command.Parameters.Add("@DayDate", SqlDbType.Date).Value = day.BusinessDate.ToDateTime(TimeOnly.MinValue);
        }
        if (exactShift is { } shift)
        {
            command.Parameters.Add("@ShiftSite", SqlDbType.NVarChar, -1).Value = shift.SiteId.Value;
            command.Parameters.Add("@ShiftAssignment", SqlDbType.NVarChar, -1).Value = shift.ShiftScheduleAssignmentId.Value;
            command.Parameters.Add("@ShiftId", SqlDbType.NVarChar, -1).Value = shift.ShiftId.Value;
            command.Parameters.Add("@ShiftStart", SqlDbType.DateTimeOffset).Value = shift.StartsAtUtc;
            command.Parameters.Add("@ShiftEnd", SqlDbType.DateTimeOffset).Value = shift.EndsAtUtc;
        }
        if (quantityMachine is { } machine)
        {
            command.Parameters.Add("@QuantityMachine", SqlDbType.UniqueIdentifier).Value = machine.Value;
            command.Parameters.Add("@ProducedKey", SqlDbType.NVarChar, 256).Value = MetricInputFactKeys.PartCountIncrement;
            command.Parameters.Add("@GoodKey", SqlDbType.NVarChar, 256).Value = MetricInputFactKeys.GoodQuantity;
            command.Parameters.Add("@RejectedKey", SqlDbType.NVarChar, 256).Value = MetricInputFactKeys.RejectedQuantity;
            if (previousQuantityPosition is { } previous)
                command.Parameters.Add(SqlServerUInt64.CreateParameter("@PreviousQuantityPosition", previous.Value));
        }
        if (plannedDurationOnly)
        {
            command.Parameters.Add("@DurationPlanned", SqlDbType.NVarChar, 256)
                .Value = MetricInputFactKeys.PlannedProductionDuration;
            command.Parameters.Add("@DurationRunning", SqlDbType.NVarChar, 256)
                .Value = MetricInputFactKeys.RunningDuration;
            command.Parameters.Add("@DurationIdle", SqlDbType.NVarChar, 256)
                .Value = MetricInputFactKeys.IdleDuration;
            command.Parameters.Add("@DurationStopped", SqlDbType.NVarChar, 256)
                .Value = MetricInputFactKeys.StoppedDuration;
            command.Parameters.Add("@DurationAlarm", SqlDbType.NVarChar, 256)
                .Value = MetricInputFactKeys.AlarmDuration;
            command.Parameters.Add("@DurationOffline", SqlDbType.NVarChar, 256)
                .Value = MetricInputFactKeys.OfflineDuration;
        }

        command.Parameters.Add("@ProcessorRowId", SqlDbType.BigInt).Value = processorRowId;
        command.Parameters.Add("@StreamRowId", SqlDbType.BigInt).Value = streamRowId;
        command.Parameters.Add(SqlServerUInt64.CreateParameter("@ThroughPosition", throughPosition.Value));

        command.Parameters.Add("@BatchSize", SqlDbType.Int).Value = batchSize;
        var after = SqlServerUInt64.CreateParameter("@AfterPosition", 0UL);
        command.Parameters.Add(after);
        var inputs = new List<PositionedMetricInputFact>();
        while (true)
        {
            var count = 0;
            ulong lastPosition = 0;
            var page = materializePage ? new List<PositionedMetricInputFact>(batchSize) : null;
            using var pageSpan = OperationalMetricReportingDiagnostics.Source.StartActivity("historical.page");
            long readTicks = 0, materializeTicks = 0;
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                while (true)
                {
                    var readStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    var hasRow = await reader.ReadAsync(cancellationToken);
                    readTicks += System.Diagnostics.Stopwatch.GetTimestamp() - readStart;
                    if (!hasRow) break;
                    var materializeStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    var input = MaterializeHistoricalInput(reader);
                    materializeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - materializeStart;
                    if (page is not null)
                    {
                        var contributionPosition = SqlServerUInt64.Materialize(reader.GetDecimal(reader.FieldCount - 1));
                        if (contributionPosition != input.Position.Value ||
                            contributionPosition <= (decimal)after.Value ||
                            contributionPosition > throughPosition.Value || count >= batchSize)
                            throw new InvalidDataException("Invalid historical contribution page.");
                        page.Add(input);
                    }
                    else
                    {
                        lastPosition = input.Position.Value;
                        if (retainInput is null || retainInput(input))
                            inputs.Add(input);
                    }
                    count++;
                }
            }
            pageSpan?.SetTag("rows.read", count);
            pageSpan?.SetTag("reader.read.ms", readTicks * 1000d / System.Diagnostics.Stopwatch.Frequency);
            pageSpan?.SetTag("materialize.ms", materializeTicks * 1000d / System.Diagnostics.Stopwatch.Frequency);
            if (page is not null)
            {
                page.Sort(static (left, right) => left.Position.Value.CompareTo(right.Position.Value));
                foreach (var input in page)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (input.Position.Value <= lastPosition)
                        throw new InvalidDataException("Duplicate or unordered historical contribution.");
                    lastPosition = input.Position.Value;
                    if (retainInput is null || retainInput(input))
                        inputs.Add(input);
                }
            }
            if (count < batchSize)
                break;
            after.Value = (decimal)lastPosition;
        }

        return inputs;
    }

    internal static PositionedMetricInputFact MaterializeHistoricalInput(SqlDataReader reader)
    {
        var ordinal = 0;
        var streamMachineId = new MachineId(reader.GetGuid(ordinal++));
        var streamKey = reader.GetString(ordinal++);
        var position = new MetricInputPosition(SqlServerUInt64.Materialize(reader.GetDecimal(ordinal++)));
        var factId = new MetricInputFactId(reader.GetString(ordinal++));
        var key = reader.GetString(ordinal++);
        var value = SqlServerCanonicalDecimalCodec.Deserialize(reader.GetString(ordinal++));
        var unit = reader.GetString(ordinal++);
        var startsAtUtc = reader.GetDateTimeOffset(ordinal++);
        var endsAtUtc = reader.GetDateTimeOffset(ordinal++);
        var companyId = new CompanyId(reader.GetString(ordinal++));
        var siteId = new SiteId(reader.GetString(ordinal++));
        var productionLineId = ReadNullableValue(reader, ordinal++, static value => new ProductionLineId(value));
        var machineId = new MachineId(reader.GetGuid(ordinal++));
        var shiftId = new ShiftId(reader.GetString(ordinal++));
        var scheduleId = new ShiftScheduleAssignmentId(reader.GetString(ordinal++));
        var contextId = ReadNullableValue(reader, ordinal++, static value => new ProductionContextAssignmentId(value));
        var orderId = ReadNullableValue(reader, ordinal++, static value => new ProductionOrderId(value));
        var operationId = ReadNullableValue(reader, ordinal++, static value => new OperationId(value));
        var partId = ReadNullableValue(reader, ordinal++, static value => new PartId(value));
        var operatorId = ReadNullableValue(reader, ordinal++, static value => new OperatorId(value));
        bool? planned = reader.IsDBNull(ordinal) ? null : reader.GetBoolean(ordinal);
        ordinal++;
        var plannedAssignmentId = ReadNullableValue(reader, ordinal++, static value => new PlannedProductionScheduleAssignmentId(value));
        var sourceContextId = ReadNullableValue(reader, ordinal++, static value => new ContextualizedActivityIntervalId(value));
        var sourceEligibilityId = ReadNullableValue(reader, ordinal++, static value => new ProductionTimeEligibilityIntervalId(value));
        var sourceQuantityId = ReadNullableValue(reader, ordinal++, static value => new ProductionQuantityEvidenceId(value));
        var occurrenceSiteId = new SiteId(reader.GetString(ordinal++));
        var occurrenceScheduleId = new ShiftScheduleAssignmentId(reader.GetString(ordinal++));
        var occurrenceShiftId = new ShiftId(reader.GetString(ordinal++));
        var occurrenceStartsAtUtc = reader.GetDateTimeOffset(ordinal++);
        var occurrenceEndsAtUtc = reader.GetDateTimeOffset(ordinal++);
        var productionDaySiteId = new SiteId(reader.GetString(ordinal++));
        var productionBusinessDate = DateOnly.FromDateTime(reader.GetDateTime(ordinal));

        return new PositionedMetricInputFact(
            new MetricInputStreamId(streamMachineId, streamKey),
            position,
            new DurableMetricInputFact
            {
                Id = factId,
                Key = key,
                Value = value,
                Unit = unit,
                StartsAtUtc = startsAtUtc,
                EndsAtUtc = endsAtUtc,
                CompanyId = companyId,
                SiteId = siteId,
                ProductionLineId = productionLineId,
                MachineId = machineId,
                ShiftId = shiftId,
                ShiftScheduleAssignmentId = scheduleId,
                ProductionContextAssignmentId = contextId,
                ProductionOrderId = orderId,
                OperationId = operationId,
                PartId = partId,
                OperatorId = operatorId,
                IsPlannedProductionTime = planned,
                PlannedProductionScheduleAssignmentId = plannedAssignmentId,
                SourceContextualizedActivityIntervalId = sourceContextId,
                SourceEligibilityIntervalId = sourceEligibilityId,
                SourceQuantityEvidenceId = sourceQuantityId,
            },
            new ShiftOccurrenceId(
                occurrenceSiteId,
                occurrenceScheduleId,
                occurrenceShiftId,
                occurrenceStartsAtUtc,
                occurrenceEndsAtUtc),
            new ProductionDayId(productionDaySiteId, productionBusinessDate));
    }

    private static T? ReadNullableValue<T>(
        SqlDataReader reader,
        int ordinal,
        Func<string, T> factory)
        where T : struct =>
        reader.IsDBNull(ordinal) ? null : factory(reader.GetString(ordinal));
}
