namespace FactoryConnect.Abstractions;

/// <summary>Identity of a historical result claim, not proof that it was verified.</summary>
public sealed record HistoricalVerificationIdentity
{
    public HistoricalVerificationIdentity(OperationalMetricProjectionProcessorId processorId,
        MetricAggregationCheckpoint sourceCut, OperationalMetricPublicationMetadata publication,
        string verificationContract)
    {
        ArgumentNullException.ThrowIfNull(processorId);
        ArgumentNullException.ThrowIfNull(sourceCut);
        ArgumentNullException.ThrowIfNull(publication);
        ArgumentException.ThrowIfNullOrWhiteSpace(verificationContract);
        if (publication.PublicationFormatVersion != 2)
            throw new ArgumentException("Historical verification requires format-2 publication.", nameof(publication));
        if (processorId != AvailabilityContainmentV1.ProjectionProcessorId(sourceCut.StreamId.MachineId))
            throw new ArgumentException("Processor must bind the exact source machine.", nameof(processorId));
        ProcessorId = processorId;
        SourceCut = sourceCut;
        Publication = publication;
        VerificationContract = verificationContract;
    }

    public OperationalMetricProjectionProcessorId ProcessorId { get; }
    public MetricAggregationCheckpoint SourceCut { get; }
    public OperationalMetricPublicationMetadata Publication { get; }
    public string VerificationContract { get; }
}
