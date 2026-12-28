-- No backfill: existing attempts cannot establish which request initiated them.
CREATE TABLE dbo.HistoricalVerificationRequestAttempt
(
    RequestId uniqueidentifier NOT NULL,
    ResultId binary(32) NOT NULL,
    ClaimNumber int NOT NULL,
    AttemptId uniqueidentifier NOT NULL,
    CONSTRAINT PK_HVRA PRIMARY KEY (RequestId, ResultId, ClaimNumber),
    CONSTRAINT UQ_HVRA_Attempt UNIQUE (AttemptId),
    CONSTRAINT FK_HVRA_Target FOREIGN KEY (RequestId, ResultId)
        REFERENCES dbo.HistoricalVerificationTarget (RequestId, ResultId),
    CONSTRAINT FK_HVRA_Claim FOREIGN KEY (RequestId, ClaimNumber)
        REFERENCES dbo.HistoricalVerificationLifecycle (RequestId, EventNumber),
    CONSTRAINT FK_HVRA_Attempt FOREIGN KEY (AttemptId)
        REFERENCES dbo.OperationalMetricVerificationAttempt (AttemptId)
);

-- FACTORYCONNECT MIGRATION BATCH --
CREATE TRIGGER dbo.TR_HVRA_Immutable
ON dbo.HistoricalVerificationRequestAttempt
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted)
        THROW 51025, 'Verification request attempt links are immutable.', 1;
    IF EXISTS (
        SELECT 1 FROM inserted i
        JOIN dbo.HistoricalVerificationRequest h ON h.RequestId=i.RequestId
        JOIN dbo.HistoricalVerificationLifecycle c ON c.RequestId=i.RequestId AND c.EventNumber=i.ClaimNumber
        JOIN dbo.OperationalMetricVerificationAttempt a ON a.AttemptId=i.AttemptId
        WHERE c.ExecutionState<>1 OR a.ResultId<>i.ResultId
           OR a.VerificationContractKey<>h.VerificationContractKey
           OR DATALENGTH(a.VerificationContractKey)<>DATALENGTH(h.VerificationContractKey))
        THROW 51026, 'Verification request attempt identity mismatch.', 1;
END;
