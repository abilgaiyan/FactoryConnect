using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

public sealed record ProductionLineOeeReport(
    ProductionDayId ProductionDayId, ProductionLineId ProductionLineId,
    int ExpectedOccurrences, int QualifiedOccurrences, AggregateOeeResult Metrics);

/// <summary>Aggregates the requested machine roster, not an inferred complete factory inventory.</summary>
public sealed class ProductionLineOeeReader(
    IProductionDayShiftOperationalMetricReader shifts,
    AggregateOeeEvidenceReader evidence)
{
    public async ValueTask<IReadOnlyList<ProductionLineOeeReport>> ReadAsync(
        ProductionDayShiftOperationalMetricQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned ||
            query.Metrics is not null || query.Statuses is not null)
            throw new ArgumentException("Aggregate reporting requires unfiltered, unpartitioned shift evidence.", nameof(query));

        var reports = await shifts.ReadAsync(query, cancellationToken);
        var selected = query.Sources.Select(x => (x.Source, x.ProductionDayId)).ToHashSet();
        if (reports.Any(x => !selected.Contains((x.Source, x.ProductionDayId)) ||
            x.ContextKey != query.ContextKey) ||
            reports.GroupBy(x => (x.Source.MachineId, x.ShiftOccurrenceId)).Any(g => g.Count() > 1))
            throw new InvalidDataException("Aggregate reporting received foreign or duplicate shift occurrences.");

        // An empty machine roster cannot establish line membership from shift rows.
        // Withhold results rather than silently excluding an expected machine.
        if (!selected.SetEquals(reports.Select(x => (x.Source, x.ProductionDayId))))
            return [];

        var results = new List<ProductionLineOeeReport>();
        foreach (var group in reports.GroupBy(x => (x.ProductionDayId, x.ProductionLineId)))
        {
            var operands = new List<AggregateOeeOperands?>();
            foreach (var row in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                operands.Add(row.SourceRevision is null ? null : await evidence.ReadAsync(
                    new ShiftOperationalMetricReport(row.Source.ProcessorId, row.Source.MachineId,
                        row.ShiftOccurrenceId, row.ContextKey, row.SourceRevision, row.Metrics),
                    cancellationToken));
            }
            results.Add(new(group.Key.ProductionDayId, group.Key.ProductionLineId,
                operands.Count, operands.Count(x => x is not null), AggregateOeeCalculator.Calculate(operands)));
        }
        return results;
    }
}
