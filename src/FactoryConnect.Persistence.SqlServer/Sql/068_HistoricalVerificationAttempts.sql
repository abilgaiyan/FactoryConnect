-- Completed attempts only. Result identity is resolved from the immutable archive.
-- Contract key is exact UTF-16LE bytes (no SQL string padding equivalence).
CREATE TABLE dbo.OperationalMetricVerificationAttempt
(
    AttemptId uniqueidentifier NOT NULL,
    ResultId binary(32) NOT NULL,
    VerificationContractKey varbinary(512) NOT NULL,
    StartedAtUtc datetimeoffset(7) NOT NULL,
    CompletedAtUtc datetimeoffset(7) NOT NULL,
    Outcome tinyint NOT NULL,
    CONSTRAINT PK_OMVA PRIMARY KEY (AttemptId),
    CONSTRAINT FK_OMVA_Result FOREIGN KEY (ResultId)
        REFERENCES dbo.OperationalMetricPublicationResultArchive (ResultId),
    CONSTRAINT CK_OMVA_AttemptId CHECK
        (AttemptId <> '00000000-0000-0000-0000-000000000000'),
    CONSTRAINT CK_OMVA_Contract CHECK
        (DATALENGTH(VerificationContractKey) BETWEEN 2 AND 512
         AND DATALENGTH(VerificationContractKey) % 2 = 0),
    CONSTRAINT CK_OMVA_Outcome CHECK (Outcome IN (1,2,3,4,5,6)),
    CONSTRAINT CK_OMVA_Time CHECK
        (DATEPART(TZOFFSET, StartedAtUtc) = 0
         AND DATEPART(TZOFFSET, CompletedAtUtc) = 0
         AND CompletedAtUtc >= StartedAtUtc)
);

CREATE NONCLUSTERED INDEX IX_OMVA_ResultContract
    ON dbo.OperationalMetricVerificationAttempt (ResultId, VerificationContractKey, Outcome);

-- FACTORYCONNECT MIGRATION BATCH --
CREATE TRIGGER dbo.TR_OMVA_Immutable
ON dbo.OperationalMetricVerificationAttempt
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted)
        THROW 51021, 'Completed verification attempts cannot be updated or deleted.', 1;
END;
