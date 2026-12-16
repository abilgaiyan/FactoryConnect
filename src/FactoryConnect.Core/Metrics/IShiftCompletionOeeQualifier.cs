using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Checks current durable completion and canonical source/reference-time proof
/// against one exact projected occurrence. Missing proof must not become zero.</summary>
public interface IShiftCompletionOeeQualifier
{
    ValueTask<bool> IsQualifiedAsync(ProductionDayShiftOperationalMetricReport report,
        AggregateOeeOperands operands, CancellationToken cancellationToken);
}
