-- Narrow ordered discovery of immutable archive identities before metadata retrieval.
CREATE NONCLUSTERED INDEX IX_OMPRA_VerificationDiscovery
    ON dbo.OperationalMetricPublicationResultArchive
        (OperationalMetricProjectionProcessorRowId, SourceRevisionPosition, ResultId);
