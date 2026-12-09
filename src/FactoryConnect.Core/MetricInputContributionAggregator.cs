using FactoryConnect.Abstractions;

namespace FactoryConnect.Core;

public static class MetricInputContributionAggregator
{
    public static MetricAggregateContributionSet Aggregate(
        MetricInputStreamId streamId,
        IReadOnlyList<PositionedMetricInputFact> inputs)
    {
        ArgumentNullException.ThrowIfNull(streamId);
        ArgumentNullException.ThrowIfNull(inputs);

        var ordered = ValidateAndOrder(streamId, inputs);
        var shiftGroups = new Dictionary<ShiftMetricAggregateKey, AggregateAccumulator>();
        var dayGroups = new Dictionary<ProductionDayMetricAggregateKey, AggregateAccumulator>();

        foreach (var input in ordered)
        {
            var fact = input.Fact;
            var shiftKey = new ShiftMetricAggregateKey(
                fact.MachineId,
                input.ShiftOccurrenceId,
                fact.Key);
            var dayKey = new ProductionDayMetricAggregateKey(
                fact.MachineId,
                input.ProductionDayId,
                fact.Key);

            Add(shiftGroups, shiftKey, fact);
            Add(dayGroups, dayKey, fact);
        }

        var shiftContributions = shiftGroups
            .OrderBy(static pair => pair.Key.MachineId.Value)
            .ThenBy(static pair => pair.Key.ShiftOccurrenceId.SiteId.Value, StringComparer.Ordinal)
            .ThenBy(static pair => pair.Key.ShiftOccurrenceId.StartsAtUtc)
            .ThenBy(static pair => pair.Key.ShiftOccurrenceId.EndsAtUtc)
            .ThenBy(static pair => pair.Key.ShiftOccurrenceId.ShiftScheduleAssignmentId.Value, StringComparer.Ordinal)
            .ThenBy(static pair => pair.Key.ShiftOccurrenceId.ShiftId.Value, StringComparer.Ordinal)
            .ThenBy(static pair => pair.Key.MetricInputKey, StringComparer.Ordinal)
            .Select(static pair => new ShiftMetricAggregateContribution(
                pair.Key,
                pair.Value.ToValue()))
            .ToArray();

        var productionDayContributions = dayGroups
            .OrderBy(static pair => pair.Key.MachineId.Value)
            .ThenBy(static pair => pair.Key.ProductionDayId.SiteId.Value, StringComparer.Ordinal)
            .ThenBy(static pair => pair.Key.ProductionDayId.BusinessDate)
            .ThenBy(static pair => pair.Key.MetricInputKey, StringComparer.Ordinal)
            .Select(static pair => new ProductionDayMetricAggregateContribution(
                pair.Key,
                pair.Value.ToValue()))
            .ToArray();

        return new MetricAggregateContributionSet(
            shiftContributions,
            productionDayContributions);
    }

    // Allows SQL readers to validate and aggregate a pinned cut incrementally.
    public sealed class OrderedAccumulator(MetricInputStreamId streamId)
    {
        private readonly HashSet<MetricInputFactId> factIds = new();
        private MetricInputPosition? previous;
        private readonly Dictionary<ShiftMetricAggregateKey, AggregateAccumulator> shiftGroups = new();
        private readonly Dictionary<ProductionDayMetricAggregateKey, AggregateAccumulator> dayGroups = new();

        public void Append(PositionedMetricInputFact input)
        {
            ArgumentNullException.ThrowIfNull(input);
            if (input.StreamId != streamId || input.Fact.MachineId != streamId.MachineId)
                throw new ArgumentException("Metric input must belong to the configured metric input stream and machine.");
            if (previous is { } prior && prior.Value >= input.Position.Value)
                throw new ArgumentException("Metric input positions must be strictly increasing.");
            if (!factIds.Add(input.Fact.Id))
                throw new ArgumentException("Metric input fact identities must be unique within an aggregation set.");
            previous = input.Position;
            var fact = input.Fact;
            var shiftKey = new ShiftMetricAggregateKey(
                fact.MachineId,
                input.ShiftOccurrenceId,
                fact.Key);
            var dayKey = new ProductionDayMetricAggregateKey(
                fact.MachineId,
                input.ProductionDayId,
                fact.Key);

            Add(shiftGroups, shiftKey, fact);
            Add(dayGroups, dayKey, fact);
        }

        public MetricAggregateContributionSet Complete(
            Func<ShiftMetricAggregateKey, bool>? includeShift = null,
            Func<ProductionDayMetricAggregateKey, bool>? includeDay = null)
        {
            var shiftContributions = shiftGroups
                .Select(static pair => new ShiftMetricAggregateContribution(pair.Key, pair.Value.ToValue()))
                .Where(contribution => includeShift is null || includeShift(contribution.Key))
                .OrderBy(static pair => pair.Key.MachineId.Value)
                .ThenBy(static pair => pair.Key.ShiftOccurrenceId.SiteId.Value, StringComparer.Ordinal)
                .ThenBy(static pair => pair.Key.ShiftOccurrenceId.StartsAtUtc)
                .ThenBy(static pair => pair.Key.ShiftOccurrenceId.EndsAtUtc)
                .ThenBy(static pair => pair.Key.ShiftOccurrenceId.ShiftScheduleAssignmentId.Value, StringComparer.Ordinal)
                .ThenBy(static pair => pair.Key.ShiftOccurrenceId.ShiftId.Value, StringComparer.Ordinal)
                .ThenBy(static pair => pair.Key.MetricInputKey, StringComparer.Ordinal)
                .ToArray();
    
            var productionDayContributions = dayGroups
                .Select(static pair => new ProductionDayMetricAggregateContribution(pair.Key, pair.Value.ToValue()))
                .Where(contribution => includeDay is null || includeDay(contribution.Key))
                .OrderBy(static pair => pair.Key.MachineId.Value)
                .ThenBy(static pair => pair.Key.ProductionDayId.SiteId.Value, StringComparer.Ordinal)
                .ThenBy(static pair => pair.Key.ProductionDayId.BusinessDate)
                .ThenBy(static pair => pair.Key.MetricInputKey, StringComparer.Ordinal)
                .ToArray();
    
            return new MetricAggregateContributionSet(
                shiftContributions,
                productionDayContributions);
        
        }
    }

    private static IReadOnlyList<PositionedMetricInputFact> ValidateAndOrder(
        MetricInputStreamId streamId,
        IReadOnlyList<PositionedMetricInputFact> inputs)
    {
        var factIds = new HashSet<MetricInputFactId>();

        var alreadyOrdered = true;
        MetricInputPosition? previous = null;
        foreach (var input in inputs)
        {
            ArgumentNullException.ThrowIfNull(input);
            if (previous is { } prior && prior.Value >= input.Position.Value)
                alreadyOrdered = false;
            previous = input.Position;

            if (input.StreamId != streamId || input.Fact.MachineId != streamId.MachineId)
            {
                throw new ArgumentException(
                    "Metric input must belong to the configured metric input stream and machine.",
                    nameof(inputs));
            }

            if (!factIds.Add(input.Fact.Id))
            {
                throw new ArgumentException(
                    "Metric input fact identities must be unique within an aggregation set.",
                    nameof(inputs));
            }
        }

        // SQL historical readers already return position order. Keep all identity
        // validation, but avoid allocating and sorting another full input array.
        if (alreadyOrdered)
            return inputs;

        var sorted = inputs.OrderBy(static input => input.Position.Value).ToArray();
        for (var i = 1; i < sorted.Length; i++)
        {
            if (sorted[i - 1].Position == sorted[i].Position)
                throw new ArgumentException(
                    "Metric input positions must be unique within an aggregation set.", nameof(inputs));
        }
        return sorted;
    }

    private static void Add<TKey>(
        Dictionary<TKey, AggregateAccumulator> groups,
        TKey key,
        DurableMetricInputFact fact)
        where TKey : notnull
    {
        if (!groups.TryGetValue(key, out var accumulator))
        {
            groups.Add(key, AggregateAccumulator.From(fact));
            return;
        }

        accumulator.Add(fact);
    }

    private sealed class AggregateAccumulator
    {
        private decimal _value;
        private long _inputCount;
        private DateTimeOffset _firstInputTimestamp;
        private DateTimeOffset _lastInputTimestamp;

        private AggregateAccumulator(
            decimal value,
            string unit,
            DateTimeOffset firstInputTimestamp,
            DateTimeOffset lastInputTimestamp)
        {
            _value = value;
            Unit = unit;
            _inputCount = 1;
            _firstInputTimestamp = firstInputTimestamp;
            _lastInputTimestamp = lastInputTimestamp;
        }

        private string Unit { get; }

        public static AggregateAccumulator From(DurableMetricInputFact fact) =>
            new(
                fact.Value,
                fact.Unit,
                fact.StartsAtUtc,
                fact.EndsAtUtc);

        public void Add(DurableMetricInputFact fact)
        {
            if (!string.Equals(Unit, fact.Unit, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Metric inputs with the same aggregate key must use the same unit.");
            }

            _value = checked(_value + fact.Value);
            _inputCount = checked(_inputCount + 1);

            if (fact.StartsAtUtc < _firstInputTimestamp)
            {
                _firstInputTimestamp = fact.StartsAtUtc;
            }

            if (fact.EndsAtUtc > _lastInputTimestamp)
            {
                _lastInputTimestamp = fact.EndsAtUtc;
            }
        }

        public MetricAggregateValue ToValue() =>
            new(
                _value,
                Unit,
                _inputCount,
                _firstInputTimestamp,
                _lastInputTimestamp);
    }
}
