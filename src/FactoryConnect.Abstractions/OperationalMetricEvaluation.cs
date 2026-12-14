using System.Collections.ObjectModel;

namespace FactoryConnect.Abstractions;

public enum OperationalMetricEvaluationStatus
{
    Calculated,
    Unavailable,
    InsufficientEvidence,
}

public enum OperationalMetricEvaluationReasonCode
{
    MissingOperand,
    MissingReferenceTime,
    ZeroDenominator,
    UnsupportedScope,
    DependencyUnavailable,
    DependencyInsufficientEvidence,
    RunningOutsidePlannedProduction = 6,
    ResultOutsideDomain = 7,
}

public sealed record OperationalMetricAggregateSourceIdentity
{
    public OperationalMetricAggregateSourceIdentity(
        MetricAggregationProcessorId processorId,
        MachineId machineId,
        OperationalMetricPeriodId periodId,
        string componentKey)
    {
        ArgumentNullException.ThrowIfNull(processorId);
        if (machineId.IsEmpty)
        {
            throw new ArgumentException("Machine identifier must not be empty.", nameof(machineId));
        }

        ArgumentNullException.ThrowIfNull(periodId);
        ArgumentException.ThrowIfNullOrWhiteSpace(componentKey);

        ProcessorId = processorId;
        MachineId = machineId;
        PeriodId = periodId;
        ComponentKey = componentKey;
    }

    public MetricAggregationProcessorId ProcessorId { get; }

    public MachineId MachineId { get; }

    public OperationalMetricPeriodId PeriodId { get; }

    public string ComponentKey { get; }
}

public abstract record OperationalMetricOperandEvidence
{
    private protected OperationalMetricOperandEvidence(string operandName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operandName);
        OperandName = operandName;
    }

    public string OperandName { get; }
}

public sealed record MetricOperandEvidence : OperationalMetricOperandEvidence
{
    public MetricOperandEvidence(
        string operandName,
        OperationalMetricAggregateSourceIdentity sourceIdentity,
        MetricAggregationCheckpoint sourceRevision,
        MetricDimension dimension,
        decimal value,
        string unit,
        long inputCount,
        DateTimeOffset firstInputTimestamp,
        DateTimeOffset lastInputTimestamp)
        : base(operandName)
    {
        ArgumentNullException.ThrowIfNull(sourceIdentity);
        ArgumentNullException.ThrowIfNull(sourceRevision);
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputCount);

        if (sourceIdentity.ProcessorId != sourceRevision.ProcessorId)
        {
            throw new ArgumentException(
                "Operand source identity and source revision must belong to the same aggregation processor.",
                nameof(sourceRevision));
        }

        if (sourceRevision.StreamId.MachineId != sourceIdentity.MachineId)
        {
            throw new ArgumentException(
                "Operand source revision must belong to the source machine stream.",
                nameof(sourceRevision));
        }

        if (lastInputTimestamp < firstInputTimestamp)
        {
            throw new ArgumentException(
                "Last input timestamp must not precede the first input timestamp.",
                nameof(lastInputTimestamp));
        }

        SourceIdentity = sourceIdentity;
        SourceRevision = sourceRevision;
        Dimension = dimension;
        Value = value;
        Unit = unit;
        InputCount = inputCount;
        FirstInputTimestamp = firstInputTimestamp;
        LastInputTimestamp = lastInputTimestamp;
    }

    public OperationalMetricAggregateSourceIdentity SourceIdentity { get; }

    public MetricAggregationCheckpoint SourceRevision { get; }

    public MetricDimension Dimension { get; }

    public decimal Value { get; }

    public string Unit { get; }

    public long InputCount { get; }

    public DateTimeOffset FirstInputTimestamp { get; }

    public DateTimeOffset LastInputTimestamp { get; }
}

public sealed record OperationalMetricDependencyEvidence : OperationalMetricOperandEvidence
{
    public OperationalMetricDependencyEvidence(
        string operandName,
        OperationalMetricDefinitionId definitionId,
        OperationalMetricEvaluation evaluation)
        : base(operandName)
    {
        ArgumentNullException.ThrowIfNull(definitionId);
        ArgumentNullException.ThrowIfNull(evaluation);

        if (evaluation.Key.DefinitionId != definitionId)
        {
            throw new ArgumentException(
                "Dependency evidence must reference the exact evaluated metric definition.",
                nameof(evaluation));
        }

        DefinitionId = definitionId;
        Evaluation = evaluation;
    }

    public OperationalMetricDefinitionId DefinitionId { get; }

    public OperationalMetricEvaluation Evaluation { get; }
}

public sealed record OperationalMetricComponent
{
    public OperationalMetricComponent(
        string operandName,
        OperationalMetricAggregateSourceIdentity sourceIdentity,
        MetricDimension dimension,
        MetricAggregateValue aggregate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operandName);
        ArgumentNullException.ThrowIfNull(sourceIdentity);
        ArgumentNullException.ThrowIfNull(aggregate);

        OperandName = operandName;
        SourceIdentity = sourceIdentity;
        Dimension = dimension;
        Aggregate = aggregate;
    }

    public string OperandName { get; }

    public OperationalMetricAggregateSourceIdentity SourceIdentity { get; }

    public MetricDimension Dimension { get; }

    public MetricAggregateValue Aggregate { get; }
}

public sealed record OperationalMetricComponentSnapshot
{
    public OperationalMetricComponentSnapshot(
        OperationalMetricEvaluationKey evaluationKey,
        MetricAggregationCheckpoint revision,
        IEnumerable<OperationalMetricComponent> components,
        AvailabilityScopeConflictEvidenceV1? availabilityScopeConflictEvidence = null)
    {
        ArgumentNullException.ThrowIfNull(evaluationKey);
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(components);

        if (revision.StreamId.MachineId != evaluationKey.MachineId)
        {
            throw new ArgumentException(
                "Snapshot revision must belong to the evaluation machine stream.",
                nameof(revision));
        }

        var snapshot = components.ToArray();
        if (snapshot.Any(component => component is null))
        {
            throw new ArgumentException("Component snapshots cannot contain null values.", nameof(components));
        }

        var duplicate = snapshot
            .GroupBy(component => component.OperandName, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException(
                $"Duplicate component evidence for operand '{duplicate.Key}'.",
                nameof(components));
        }

        foreach (var component in snapshot)
        {
            if (component.SourceIdentity.ProcessorId != revision.ProcessorId ||
                component.SourceIdentity.MachineId != evaluationKey.MachineId ||
                component.SourceIdentity.PeriodId != evaluationKey.PeriodId)
            {
                throw new ArgumentException(
                    "Every component must belong to the evaluation key and coherent snapshot revision.",
                    nameof(components));
            }
        }

        availabilityScopeConflictEvidence?.ValidateBinding(evaluationKey, revision, snapshot);
        AvailabilityScopeConflictEvidence = availabilityScopeConflictEvidence;
        EvaluationKey = evaluationKey;
        Revision = revision;
        Components = new ReadOnlyCollection<OperationalMetricComponent>(snapshot);
    }

    public OperationalMetricEvaluationKey EvaluationKey { get; }

    public MetricAggregationCheckpoint Revision { get; }

    public IReadOnlyList<OperationalMetricComponent> Components { get; }

    public AvailabilityScopeConflictEvidenceV1? AvailabilityScopeConflictEvidence { get; }
}

public sealed record OperationalMetricComponentSnapshotRequest
{
    public OperationalMetricComponentSnapshotRequest(
        OperationalMetricEvaluationKey evaluationKey,
        MetricAggregationProcessorId processorId,
        IEnumerable<OperationalMetricOperandDefinition> operands,
        bool includeAvailabilityScopeConflictEvidence = false)
    {
        ArgumentNullException.ThrowIfNull(evaluationKey);
        ArgumentNullException.ThrowIfNull(processorId);
        ArgumentNullException.ThrowIfNull(operands);

        var operandSnapshot = operands.ToArray();
        if (operandSnapshot.Any(operand => operand is null))
        {
            throw new ArgumentException("Snapshot requests cannot contain null operands.", nameof(operands));
        }

        if (operandSnapshot.Any(operand => operand.Source is not OperationalMetricOperandSource.Component))
        {
            throw new ArgumentException(
                "FC-027.2 component snapshot requests may contain only component operands.",
                nameof(operands));
        }

        EvaluationKey = evaluationKey;
        ProcessorId = processorId;
        Operands = new ReadOnlyCollection<OperationalMetricOperandDefinition>(operandSnapshot);
        IncludeAvailabilityScopeConflictEvidence = includeAvailabilityScopeConflictEvidence;
    }

    public OperationalMetricEvaluationKey EvaluationKey { get; }

    public MetricAggregationProcessorId ProcessorId { get; }

    public IReadOnlyList<OperationalMetricOperandDefinition> Operands { get; }

    public bool IncludeAvailabilityScopeConflictEvidence { get; }
}

public interface IOperationalMetricComponentSnapshotReader
{
    ValueTask<OperationalMetricComponentSnapshot> ReadAsync(
        OperationalMetricComponentSnapshotRequest request,
        CancellationToken cancellationToken);
}

public sealed record OperationalMetricEvaluation
{
    public OperationalMetricEvaluation(
        OperationalMetricEvaluationKey key,
        OperationalMetricEvaluationStatus status,
        decimal? value,
        string unit,
        OperationalMetricEvaluationReasonCode? reasonCode,
        string? reasonOperandName,
        MetricAggregationCheckpoint sourceRevision,
        IEnumerable<MetricOperandEvidence> operandEvidence,
        IEnumerable<OperationalMetricDependencyEvidence>? dependencyEvidence = null,
        AvailabilityScopeConflictEvidenceV1? availabilityScopeConflictEvidence = null,
        string? evaluationPolicyId = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        ArgumentNullException.ThrowIfNull(sourceRevision);
        ArgumentNullException.ThrowIfNull(operandEvidence);

        if (sourceRevision.StreamId.MachineId != key.MachineId)
        {
            throw new ArgumentException(
                "Evaluation source revision must belong to the evaluation machine stream.",
                nameof(sourceRevision));
        }

        var evidenceSnapshot = operandEvidence.ToArray();
        if (evidenceSnapshot.Any(evidence => evidence is null))
        {
            throw new ArgumentException("Operand evidence cannot contain null values.", nameof(operandEvidence));
        }

        if (evidenceSnapshot.Any(evidence => evidence.SourceRevision != sourceRevision))
        {
            throw new ArgumentException(
                "All operand evidence must come from the evaluation source revision.",
                nameof(operandEvidence));
        }

        var dependencySnapshot = dependencyEvidence?.ToArray() ?? [];
        if (dependencySnapshot.Any(evidence => evidence is null))
        {
            throw new ArgumentException("Dependency evidence cannot contain null values.", nameof(dependencyEvidence));
        }

        foreach (var dependency in dependencySnapshot)
        {
            if (dependency.Evaluation.SourceRevision != sourceRevision ||
                dependency.Evaluation.Key.MachineId != key.MachineId ||
                dependency.Evaluation.Key.PeriodId != key.PeriodId ||
                dependency.Evaluation.Key.ContextKey != key.ContextKey)
            {
                throw new ArgumentException(
                    "Dependency evidence must belong to the evaluation identity and coherent source revision.",
                    nameof(dependencyEvidence));
            }
        }

        if (status == OperationalMetricEvaluationStatus.Calculated)
        {
            if (value is null || reasonCode is not null || reasonOperandName is not null)
            {
                throw new ArgumentException("Calculated evaluations require a value and no failure reason.", nameof(status));
            }
        }
        else if (value is not null || reasonCode is null)
        {
            throw new ArgumentException("Non-calculated evaluations require a reason and no value.", nameof(status));
        }

        if (evaluationPolicyId is not null && evaluationPolicyId != AvailabilityContainmentV1.PolicyId)
        {
            throw new ArgumentException("Unsupported evaluation policy.", nameof(evaluationPolicyId));
        }
        if ((reasonCode == OperationalMetricEvaluationReasonCode.RunningOutsidePlannedProduction) != (availabilityScopeConflictEvidence is not null) ||
            (availabilityScopeConflictEvidence is not null && (status != OperationalMetricEvaluationStatus.Unavailable || evaluationPolicyId != AvailabilityContainmentV1.PolicyId)))
        {
            throw new ArgumentException("Conflict classification requires its witness and versioned policy.", nameof(availabilityScopeConflictEvidence));
        }
        if (availabilityScopeConflictEvidence is not null &&
            (key.DefinitionId != new OperationalMetricDefinitionId(CanonicalMetricKeys.Availability, "1.0") ||
             reasonOperandName != "ActualProductionTime" || unit != OperationalMetricUnits.Ratio))
        {
            throw new ArgumentException("Conflict witness applies only to built-in Availability 1.0.", nameof(key));
        }
        availabilityScopeConflictEvidence?.ValidateBinding(key, sourceRevision, evidenceSnapshot.Select(evidence =>
            new OperationalMetricComponent(evidence.OperandName, evidence.SourceIdentity, evidence.Dimension,
                new MetricAggregateValue(evidence.Value, evidence.Unit, evidence.InputCount, evidence.FirstInputTimestamp, evidence.LastInputTimestamp))));
        AvailabilityScopeConflictEvidence = availabilityScopeConflictEvidence;
        EvaluationPolicyId = evaluationPolicyId;
        Key = key;
        Status = status;
        Value = value;
        Unit = unit;
        ReasonCode = reasonCode;
        ReasonOperandName = reasonOperandName;
        SourceRevision = sourceRevision;
        OperandEvidence = new ReadOnlyCollection<MetricOperandEvidence>(evidenceSnapshot);
        DependencyEvidence = new ReadOnlyCollection<OperationalMetricDependencyEvidence>(dependencySnapshot);
        Evidence = new ReadOnlyCollection<OperationalMetricOperandEvidence>(
            [.. evidenceSnapshot, .. dependencySnapshot]);
    }

    public OperationalMetricEvaluationKey Key { get; }

    public OperationalMetricEvaluationStatus Status { get; }

    public decimal? Value { get; }

    public string Unit { get; }

    public OperationalMetricEvaluationReasonCode? ReasonCode { get; }

    public string? ReasonOperandName { get; }

    public MetricAggregationCheckpoint SourceRevision { get; }

    public IReadOnlyList<MetricOperandEvidence> OperandEvidence { get; }

    public IReadOnlyList<OperationalMetricDependencyEvidence> DependencyEvidence { get; }

    public IReadOnlyList<OperationalMetricOperandEvidence> Evidence { get; }

    public AvailabilityScopeConflictEvidenceV1? AvailabilityScopeConflictEvidence { get; }

    public string? EvaluationPolicyId { get; }
}

public interface IOperationalMetricEvaluator
{
    ValueTask<OperationalMetricEvaluation> EvaluateAsync(
        OperationalMetricEvaluationKey evaluationKey,
        CancellationToken cancellationToken);
}
