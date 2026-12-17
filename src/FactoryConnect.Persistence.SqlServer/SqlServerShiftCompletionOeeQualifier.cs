using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Read-only completion qualification; no metric or evidence publication.</summary>
public sealed class SqlServerShiftCompletionOeeQualifier(string? connectionString) : IShiftCompletionOeeQualifier
{
    public async ValueTask<bool> IsQualifiedAsync(ProductionDayShiftOperationalMetricReport report,
        AggregateOeeOperands operands, CancellationToken cancellationToken) =>
        await ReadBlockerAsync(report, operands, cancellationToken).ConfigureAwait(false) == ShiftCompletionOeeBlocker.None;

    public async ValueTask<ShiftCompletionOeeBlocker> ReadBlockerAsync(ProductionDayShiftOperationalMetricReport report,
        AggregateOeeOperands operands, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(operands);
        if (connectionString is null || report.SourceRevision is not { } revision ||
            report.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned)
            return ShiftCompletionOeeBlocker.CompletionProofUnavailable;
        var proof = await new SqlServerCompletedShiftIdealTimeReader(connectionString)
            .ReadAtReferenceTimeCutAsync(revision, report.Source.MachineId, report.ShiftOccurrenceId, cancellationToken);
        if (proof is null)
            return ShiftCompletionOeeBlocker.CompletionProofUnavailable;
        if (proof.ProductionDayId != report.ProductionDayId)
            return ShiftCompletionOeeBlocker.CompletionIdentityMismatch;
        if (proof.Cut.AggregationRevision != revision)
            return ShiftCompletionOeeBlocker.CompletionRevisionMismatch;
        if (operands.TotalQuantity != proof.Completion.ProducedQuantity ||
            operands.GoodQuantity != proof.Completion.GoodQuantity)
            return ShiftCompletionOeeBlocker.CompletionQuantityMismatch;
        return operands.IdealProductionDuration != proof.Completion.IdealProductionSeconds
            ? ShiftCompletionOeeBlocker.CompletionReferenceTimeMismatch : ShiftCompletionOeeBlocker.None;
    }
}
