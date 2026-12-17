using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Metrics;

/// <summary>Checks current durable completion and canonical source/reference-time proof
/// against one exact projected occurrence. Missing proof must not become zero.</summary>
public enum ShiftCompletionOeeBlocker
{
    None,
    CompletionProofUnavailable,
    CompletionIdentityMismatch,
    CompletionRevisionMismatch,
    CompletionQuantityMismatch,
    CompletionReferenceTimeMismatch
}

public interface IShiftCompletionOeeQualifier
{
    ValueTask<bool> IsQualifiedAsync(ProductionDayShiftOperationalMetricReport report,
        AggregateOeeOperands operands, CancellationToken cancellationToken);

    async ValueTask<ShiftCompletionOeeBlocker> ReadBlockerAsync(ProductionDayShiftOperationalMetricReport report,
        AggregateOeeOperands operands, CancellationToken cancellationToken) =>
        await IsQualifiedAsync(report, operands, cancellationToken).ConfigureAwait(false)
            ? ShiftCompletionOeeBlocker.None : ShiftCompletionOeeBlocker.CompletionProofUnavailable;
}
