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

public sealed record ShiftCompletionOeeRequest(ProductionDayShiftOperationalMetricReport Report,
    AggregateOeeOperands Operands);

public interface IShiftCompletionOeeQualifier
{
    ValueTask<bool> IsQualifiedAsync(ProductionDayShiftOperationalMetricReport report,
        AggregateOeeOperands operands, CancellationToken cancellationToken);

    async ValueTask<ShiftCompletionOeeBlocker> ReadBlockerAsync(ProductionDayShiftOperationalMetricReport report,
        AggregateOeeOperands operands, CancellationToken cancellationToken) =>
        await IsQualifiedAsync(report, operands, cancellationToken).ConfigureAwait(false)
            ? ShiftCompletionOeeBlocker.None : ShiftCompletionOeeBlocker.CompletionProofUnavailable;
    /// <summary>Return one blocker per request, in input order. The default preserves single-read semantics.</summary>
    async ValueTask<IReadOnlyList<ShiftCompletionOeeBlocker>> ReadBlockersAsync(
        IReadOnlyList<ShiftCompletionOeeRequest> requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new ShiftCompletionOeeBlocker[requests.Count];
        for (var index = 0; index < requests.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var request = requests[index];
            results[index] = await ReadBlockerAsync(request.Report, request.Operands, cancellationToken).ConfigureAwait(false);
        }
        return results;
    }
}
