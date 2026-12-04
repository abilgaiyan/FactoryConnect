ALTER TABLE dbo.SupervisorAcceptedShiftProduction ADD SupervisorSourcePosition bigint NULL;
-- FACTORYCONNECT MIGRATION BATCH --
;WITH positions AS
(
    SELECT PublicationId, ROW_NUMBER() OVER (ORDER BY PublishedAtUtc, PublicationId) AS SourcePosition
    FROM dbo.SupervisorAcceptedShiftProduction
    WHERE AuthorityReference = N'supervisor-authoritative-v1'
)
UPDATE p SET SupervisorSourcePosition = positions.SourcePosition
FROM dbo.SupervisorAcceptedShiftProduction p JOIN positions ON positions.PublicationId = p.PublicationId;
CREATE UNIQUE INDEX UX_SupervisorAcceptedShiftProduction_SourcePosition
    ON dbo.SupervisorAcceptedShiftProduction(SupervisorSourcePosition)
    WHERE SupervisorSourcePosition IS NOT NULL;
