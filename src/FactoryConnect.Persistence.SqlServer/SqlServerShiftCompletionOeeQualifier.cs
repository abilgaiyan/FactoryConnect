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
        return Qualify(report, operands, revision, proof);
    }

    public async ValueTask<IReadOnlyList<ShiftCompletionOeeBlocker>> ReadBlockersAsync(
        IReadOnlyList<ShiftCompletionOeeRequest> requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        cancellationToken.ThrowIfCancellationRequested();
        using var timing = OperationalMetricReportingDiagnostics.Source.StartActivity("completion.qualification.batch");
        timing?.SetTag("input.count", requests.Count);
        var results = new ShiftCompletionOeeBlocker[requests.Count];
        Array.Fill(results, ShiftCompletionOeeBlocker.CompletionProofUnavailable);
        var eligible = new List<SqlServerCompletedShiftIdealTimeReader.ReferenceTimeRequest>();
        var indices = new List<int>();
        for (var i = 0; i < requests.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var request = requests[i];
            ArgumentNullException.ThrowIfNull(request.Report);
            ArgumentNullException.ThrowIfNull(request.Operands);
            if (connectionString is null || request.Report.SourceRevision is not { } revision ||
                request.Report.ContextKey != OperationalMetricEvaluationContextKey.Unpartitioned)
                continue;
            eligible.Add(new(revision, request.Report.Source.MachineId, request.Report.ShiftOccurrenceId));
            indices.Add(i);
        }
        if (connectionString is null || eligible.Count == 0)
        {
            timing?.SetTag("stage.completed", true);
            return results;
        }
        var proofs = await new SqlServerCompletedShiftIdealTimeReader(connectionString)
            .ReadAtReferenceTimeCutsAsync(eligible, cancellationToken).ConfigureAwait(false);
        if (proofs.Count != eligible.Count)
            throw new InvalidDataException("Completion proof reader returned a misaligned batch.");
        for (var j = 0; j < indices.Count; j++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var i = indices[j];
            results[i] = Qualify(requests[i].Report, requests[i].Operands, eligible[j].Checkpoint, proofs[j]);
        }
        timing?.SetTag("stage.completed", true);
        return results;
    }

    private static ShiftCompletionOeeBlocker Qualify(ProductionDayShiftOperationalMetricReport report,
        AggregateOeeOperands operands, MetricAggregationCheckpoint revision,
        SqlServerCompletedShiftIdealTimeReader.ReferenceTimeEvidence? proof)
    {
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
