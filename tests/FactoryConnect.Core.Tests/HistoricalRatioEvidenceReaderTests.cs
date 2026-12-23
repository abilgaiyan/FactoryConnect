using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class HistoricalRatioEvidenceReaderTests
{
    [Theory]
    [InlineData("zero", true)]
    [InlineData("stale", false)]
    [InlineData("missing", false)]
    [InlineData("invalid-zero", false)]
    public async Task HistoricalReportsBatchExactShiftsAndPreserveQualification(string scenario, bool qualified)
    {
        var machine = MachineId.New();
        var site = new SiteId("site");
        var day = new ProductionDayId(site, new DateOnly(2026, 12, 1));
        var processor = new OperationalMetricProjectionProcessorId("projection");
        var source = new OperationalMetricReportingSource(machine, processor);
        var context = OperationalMetricEvaluationContextKey.Unpartitioned;
        var revision = new MetricAggregationCheckpoint(new MetricAggregationProcessorId("aggregation"),
            new MetricInputStreamId(machine, "input"), new MetricInputPosition(1));
        var later = new MetricAggregationCheckpoint(revision.ProcessorId, revision.StreamId, new MetricInputPosition(2));
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        (ProductionDayShiftOperationalMetricReport Row, OperationalMetricProjection[] Details) Build(int index)
        {
            var shift = new ShiftOccurrenceId(site, new ShiftScheduleAssignmentId("assignment"),
                new ShiftId(index == 0 ? "first" : "second"), start.AddHours(index * 8), start.AddHours((index + 1) * 8));
            var period = new OperationalMetricPeriodId.Shift(shift);
            var zero = index == 1;
            OperationalMetricProjection Metric(bool quality, MetricAggregationCheckpoint cut, bool invalid)
            {
                OperationalMetricComponentProjectionEvidence Operand(string name, string key, decimal value) =>
                    new(name, new OperationalMetricAggregateSourceIdentity(cut.ProcessorId, machine, period, key),
                        cut, quality ? MetricDimension.Quantity : MetricDimension.Duration, value,
                        quality ? MetricInputFactUnits.Count : MetricInputFactUnits.Seconds, 1,
                        shift.StartsAtUtc, shift.StartsAtUtc);
                var numerator = zero ? 0m : quality ? 9m : 80m;
                var denominator = zero ? (invalid ? 1m : 0m) : quality ? 10m : 100m;
                var operands = quality
                    ? new[] { Operand("GoodQuantity", MetricInputKeys.GoodQuantity, numerator),
                        Operand("TotalQuantity", MetricInputKeys.ProducedQuantity, denominator) }
                    : new[] { Operand("ActualProductionTime", MetricInputKeys.ActualProductionTime, numerator),
                        Operand("PlannedOperatingTime", MetricInputKeys.PlannedOperatingTime, denominator) };
                return new(processor, new OperationalMetricEvaluationKey(machine, period,
                    quality ? BuiltInOperationalMetricDefinitions.QualityId : BuiltInOperationalMetricDefinitions.AvailabilityId, context),
                    zero ? OperationalMetricEvaluationStatus.Unavailable : OperationalMetricEvaluationStatus.Calculated,
                    zero ? null : quality ? 0.9m : 0.8m, OperationalMetricUnits.Ratio,
                    zero ? OperationalMetricEvaluationReasonCode.ZeroDenominator : null, null, cut, operands);
            }
            var summaries = new[] { Metric(true, revision, false), Metric(false, revision, false) };
            var row = new ProductionDayShiftOperationalMetricReport(source, day, new ProductionLineId("line"),
                shift, context, revision, summaries.Select(p => new OperationalMetricReportItem(new OperationalMetricProjectionSummary(p))));
            if (index == 1 && scenario == "missing") return (row, []);
            var cut = index == 1 && scenario == "stale" ? later : revision;
            var invalid = index == 1 && scenario == "invalid-zero";
            return (row, [Metric(true, cut, invalid), Metric(false, cut, invalid)]);
        }

        var first = Build(0);
        var second = Build(1);
        var rows = new Rows([first.Row, second.Row]);
        var query = new ProductionDayShiftOperationalMetricQuery([new(source, day)], context);
        var provider = new BatchReader([..second.Details, ..first.Details]);
        var metricReader = new OperationalMetricReportReader(provider);

        var quality = Assert.Single(await new QualityRejectionReportReader(rows, new QualityRejectionEvidenceReader(metricReader))
            .ReadAsync(query, QualityReportLevel.Factory, default));
        Assert.Equal(2, quality.ExpectedOccurrences);
        Assert.Equal(qualified ? 2 : 1, quality.QualifiedOccurrences);
        Assert.Equal(qualified ? 10m : (decimal?)null, quality.Metrics.TotalQuantity);
        Assert.Equal(qualified ? 0.9m : (decimal?)null, quality.Metrics.Quality);
        Assert.Equal(1, provider.Calls);

        var availability = Assert.Single(await new AvailabilityLossReportReader(rows, new AvailabilityLossEvidenceReader(metricReader))
            .ReadAsync(query, AvailabilityLossReportLevel.Factory, default));
        Assert.Equal(2, availability.ExpectedOccurrences);
        Assert.Equal(qualified ? 2 : 1, availability.QualifiedOccurrences);
        Assert.Equal(qualified ? 20m : (decimal?)null, availability.Metrics.NonRunningPlannedSeconds);
        Assert.Equal(qualified ? 0.2m : (decimal?)null, availability.Metrics.LossRatio);
        Assert.Equal(2, provider.Calls);
    }

    [Theory]
    [InlineData("zero", true)]
    [InlineData("different-revision", true)]
    [InlineData("stale", false)]
    [InlineData("missing", false)]
    [InlineData("invalid-zero", false)]
    public async Task AvailabilityBatchPreservesExactCutsAndInputSlots(string scenario, bool qualified)
    {
        var machine = MachineId.New();
        var site = new SiteId("site");
        var day = new ProductionDayId(site, new DateOnly(2026, 12, 1));
        var processor = new OperationalMetricProjectionProcessorId("projection");
        var source = new OperationalMetricReportingSource(machine, processor);
        var context = OperationalMetricEvaluationContextKey.Unpartitioned;
        var revision = new MetricAggregationCheckpoint(new MetricAggregationProcessorId("aggregation"),
            new MetricInputStreamId(machine, "input"), new MetricInputPosition(1));
        var later = new MetricAggregationCheckpoint(revision.ProcessorId, revision.StreamId, new MetricInputPosition(2));
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        (ProductionDayShiftOperationalMetricReport Row, OperationalMetricProjection[] Details) Build(int index)
        {
            var shift = new ShiftOccurrenceId(site, new ShiftScheduleAssignmentId("assignment"),
                new ShiftId(index == 0 ? "first" : "second"), start.AddHours(index * 8), start.AddHours((index + 1) * 8));
            var period = new OperationalMetricPeriodId.Shift(shift);
            var zero = index == 1;
            OperationalMetricProjection Metric(bool quality, MetricAggregationCheckpoint cut, bool invalid)
            {
                OperationalMetricComponentProjectionEvidence Operand(string name, string key, decimal value) =>
                    new(name, new OperationalMetricAggregateSourceIdentity(cut.ProcessorId, machine, period, key),
                        cut, quality ? MetricDimension.Quantity : MetricDimension.Duration, value,
                        quality ? MetricInputFactUnits.Count : MetricInputFactUnits.Seconds, 1,
                        shift.StartsAtUtc, shift.StartsAtUtc);
                var numerator = zero ? 0m : quality ? 9m : 80m;
                var denominator = zero ? (invalid ? 1m : 0m) : quality ? 10m : 100m;
                var operands = quality
                    ? new[] { Operand("GoodQuantity", MetricInputKeys.GoodQuantity, numerator),
                        Operand("TotalQuantity", MetricInputKeys.ProducedQuantity, denominator) }
                    : new[] { Operand("ActualProductionTime", MetricInputKeys.ActualProductionTime, numerator),
                        Operand("PlannedOperatingTime", MetricInputKeys.PlannedOperatingTime, denominator) };
                return new(processor, new OperationalMetricEvaluationKey(machine, period,
                    quality ? BuiltInOperationalMetricDefinitions.QualityId : BuiltInOperationalMetricDefinitions.AvailabilityId, context),
                    zero ? OperationalMetricEvaluationStatus.Unavailable : OperationalMetricEvaluationStatus.Calculated,
                    zero ? null : quality ? 0.9m : 0.8m, OperationalMetricUnits.Ratio,
                    zero ? OperationalMetricEvaluationReasonCode.ZeroDenominator : null, null, cut, operands);
            }
            var expectedCut = index == 1 && scenario == "different-revision" ? later : revision;
            var summaries = new[] { Metric(true, expectedCut, false), Metric(false, expectedCut, false) };
            var row = new ProductionDayShiftOperationalMetricReport(source, day, new ProductionLineId("line"),
                shift, context, expectedCut, summaries.Select(p => new OperationalMetricReportItem(new OperationalMetricProjectionSummary(p))));
            if (index == 1 && scenario == "missing") return (row, []);
            var cut = index == 1 && scenario == "stale" ? later : expectedCut;
            var invalid = index == 1 && scenario == "invalid-zero";
            return (row, [Metric(true, cut, invalid), Metric(false, cut, invalid)]);
        }

        var first = Build(0);
        var second = Build(1);
        ShiftOperationalMetricReport Request(ProductionDayShiftOperationalMetricReport row) =>
            new(row.Source.ProcessorId, row.Source.MachineId, row.ShiftOccurrenceId,
                row.ContextKey, row.SourceRevision!, row.Metrics);
        var provider = new BatchReader([..second.Details, ..first.Details]);
        var reader = new AvailabilityLossEvidenceReader(new OperationalMetricReportReader(provider));
        var requests = new ShiftOperationalMetricReport?[] { Request(second.Row), null, Request(first.Row), Request(first.Row) };
        var results = await reader.ReadManyAsync(requests, default);
        Assert.Equal(4, results.Count);
        Assert.Equal(qualified, results[0] is not null);
        Assert.Null(results[1]);
        Assert.NotNull(results[2]);
        Assert.Equal(results[2], results[3]);
        Assert.Equal(1, provider.Calls);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await reader.ReadManyAsync(requests, cancelled.Token);
        });
        Assert.Equal(1, provider.Calls);
        var repeated = await reader.ReadManyAsync(requests, default);
        Assert.Equal(results.ToArray(), repeated.ToArray());
        Assert.Equal(2, provider.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AvailabilityBatchFailureAndCancellationDoNotLeakAcrossRequests(bool cancel)
    {
        var scenario = "zero";
        var machine = MachineId.New();
        var site = new SiteId("site");
        var day = new ProductionDayId(site, new DateOnly(2026, 12, 1));
        var processor = new OperationalMetricProjectionProcessorId("projection");
        var source = new OperationalMetricReportingSource(machine, processor);
        var context = OperationalMetricEvaluationContextKey.Unpartitioned;
        var revision = new MetricAggregationCheckpoint(new MetricAggregationProcessorId("aggregation"),
            new MetricInputStreamId(machine, "input"), new MetricInputPosition(1));
        var later = new MetricAggregationCheckpoint(revision.ProcessorId, revision.StreamId, new MetricInputPosition(2));
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        (ProductionDayShiftOperationalMetricReport Row, OperationalMetricProjection[] Details) Build(int index)
        {
            var shift = new ShiftOccurrenceId(site, new ShiftScheduleAssignmentId("assignment"),
                new ShiftId(index == 0 ? "first" : "second"), start.AddHours(index * 8), start.AddHours((index + 1) * 8));
            var period = new OperationalMetricPeriodId.Shift(shift);
            var zero = index == 1;
            OperationalMetricProjection Metric(bool quality, MetricAggregationCheckpoint cut, bool invalid)
            {
                OperationalMetricComponentProjectionEvidence Operand(string name, string key, decimal value) =>
                    new(name, new OperationalMetricAggregateSourceIdentity(cut.ProcessorId, machine, period, key),
                        cut, quality ? MetricDimension.Quantity : MetricDimension.Duration, value,
                        quality ? MetricInputFactUnits.Count : MetricInputFactUnits.Seconds, 1,
                        shift.StartsAtUtc, shift.StartsAtUtc);
                var numerator = zero ? 0m : quality ? 9m : 80m;
                var denominator = zero ? (invalid ? 1m : 0m) : quality ? 10m : 100m;
                var operands = quality
                    ? new[] { Operand("GoodQuantity", MetricInputKeys.GoodQuantity, numerator),
                        Operand("TotalQuantity", MetricInputKeys.ProducedQuantity, denominator) }
                    : new[] { Operand("ActualProductionTime", MetricInputKeys.ActualProductionTime, numerator),
                        Operand("PlannedOperatingTime", MetricInputKeys.PlannedOperatingTime, denominator) };
                return new(processor, new OperationalMetricEvaluationKey(machine, period,
                    quality ? BuiltInOperationalMetricDefinitions.QualityId : BuiltInOperationalMetricDefinitions.AvailabilityId, context),
                    zero ? OperationalMetricEvaluationStatus.Unavailable : OperationalMetricEvaluationStatus.Calculated,
                    zero ? null : quality ? 0.9m : 0.8m, OperationalMetricUnits.Ratio,
                    zero ? OperationalMetricEvaluationReasonCode.ZeroDenominator : null, null, cut, operands);
            }
            var summaries = new[] { Metric(true, revision, false), Metric(false, revision, false) };
            var row = new ProductionDayShiftOperationalMetricReport(source, day, new ProductionLineId("line"),
                shift, context, revision, summaries.Select(p => new OperationalMetricReportItem(new OperationalMetricProjectionSummary(p))));
            if (index == 1 && scenario == "missing") return (row, []);
            var cut = index == 1 && scenario == "stale" ? later : revision;
            var invalid = index == 1 && scenario == "invalid-zero";
            return (row, [Metric(true, cut, invalid), Metric(false, cut, invalid)]);
        }

        var first = Build(0);
        var second = Build(1);
        ShiftOperationalMetricReport Request(ProductionDayShiftOperationalMetricReport row) =>
            new(row.Source.ProcessorId, row.Source.MachineId, row.ShiftOccurrenceId,
                row.ContextKey, row.SourceRevision!, row.Metrics);
        var requests = new ShiftOperationalMetricReport?[] { Request(first.Row), Request(second.Row) };
        var provider = new ControlledReader([..first.Details, ..second.Details]);
        var reader = new AvailabilityLossEvidenceReader(new OperationalMetricReportReader(provider));
        using var cancellation = new CancellationTokenSource();
        var pending = reader.ReadManyAsync(requests, cancellation.Token).AsTask();
        await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var independent = await reader.ReadManyAsync(requests, default).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.All(independent, item => Assert.NotNull(item));
            Assert.False(pending.IsCompleted);
            if (cancel)
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            }
            else
            {
                provider.Release.SetResult(true);
                await Assert.ThrowsAsync<InvalidDataException>(() => pending);
            }
            var repeated = await reader.ReadManyAsync(requests, default);
            Assert.Equal(independent.ToArray(), repeated.ToArray());
            Assert.Equal(3, provider.Calls);
        }
        finally
        {
            cancellation.Cancel();
            provider.Release.TrySetResult(true);
        }
    }

    private sealed class ControlledReader(IReadOnlyList<OperationalMetricProjection> projections)
        : IOperationalMetricProjectionQueryReader
    {
        private int calls;
        public int Calls => calls;
        public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<IReadOnlyList<OperationalMetricProjection>> ReadDetailsAsync(
            OperationalMetricProjectionProcessorId processorId, IReadOnlyList<OperationalMetricEvaluationKey> keys,
            CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                Entered.SetResult(true);
                await Release.Task.WaitAsync(cancellationToken);
                throw new InvalidDataException("Injected verification failure.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            return projections.Where(p => p.ProcessorId == processorId && keys.Contains(p.Key)).ToArray();
        }

        public ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadPeriodSummariesAsync(
            OperationalMetricProjectionProcessorId processorId, MachineId machineId,
            OperationalMetricPeriodId periodId, OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken) => throw new InvalidOperationException();

        public ValueTask<OperationalMetricProjection?> ReadDetailAsync(OperationalMetricProjectionProcessorId processorId,
            OperationalMetricEvaluationKey key, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private sealed class Rows(IReadOnlyList<ProductionDayShiftOperationalMetricReport> rows)
        : IProductionDayShiftOperationalMetricReader
    {
        public ValueTask<IReadOnlyList<ProductionDayShiftOperationalMetricReport>> ReadAsync(
            ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken) =>
            ValueTask.FromResult(rows);
    }

    private sealed class BatchReader(IReadOnlyList<OperationalMetricProjection> projections)
        : IOperationalMetricProjectionQueryReader
    {
        public int Calls { get; private set; }

        public ValueTask<IReadOnlyList<OperationalMetricProjection>> ReadDetailsAsync(
            OperationalMetricProjectionProcessorId processorId, IReadOnlyList<OperationalMetricEvaluationKey> keys,
            CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(2, keys.Count);
            Assert.Equal(keys[0].DefinitionId, keys[1].DefinitionId);
            Assert.NotEqual(keys[0].PeriodId, keys[1].PeriodId);
            return ValueTask.FromResult<IReadOnlyList<OperationalMetricProjection>>(
                projections.Where(p => p.ProcessorId == processorId && keys.Contains(p.Key)).ToArray());
        }

        public ValueTask<IReadOnlyList<OperationalMetricProjectionSummary>> ReadPeriodSummariesAsync(
            OperationalMetricProjectionProcessorId processorId, MachineId machineId,
            OperationalMetricPeriodId periodId, OperationalMetricEvaluationContextKey contextKey,
            CancellationToken cancellationToken) => throw new InvalidOperationException();

        public ValueTask<OperationalMetricProjection?> ReadDetailAsync(OperationalMetricProjectionProcessorId processorId,
            OperationalMetricEvaluationKey key, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
