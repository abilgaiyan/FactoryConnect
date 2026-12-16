using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Read-only completion qualification; no metric or evidence publication.</summary>
public sealed class SqlServerShiftCompletionOeeQualifier(string? connectionString) : IShiftCompletionOeeQualifier
{
    public async ValueTask<bool> IsQualifiedAsync(ProductionDayShiftOperationalMetricReport report,
        AggregateOeeOperands operands, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(operands);
        if (connectionString is null || report.SourceRevision is not { } revision ||
            report.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned)
            return false;
        var proof = await new SqlServerCompletedShiftIdealTimeReader(connectionString)
            .ReadAtReferenceTimeCutAsync(revision, report.Source.MachineId, report.ShiftOccurrenceId, cancellationToken);
        return proof is not null && proof.ProductionDayId == report.ProductionDayId &&
            proof.Cut.AggregationRevision == revision &&
            operands.TotalQuantity == proof.Completion.ProducedQuantity &&
            operands.GoodQuantity == proof.Completion.GoodQuantity &&
            operands.IdealProductionDuration == proof.Completion.IdealProductionSeconds;
    }
}
