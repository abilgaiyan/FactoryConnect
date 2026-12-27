-- Immutable submissions only. Execution state and attempts have separate lifetimes.
CREATE TABLE dbo.HistoricalVerificationRequest
(
    RequestId uniqueidentifier NOT NULL,
    RequestedByUserId uniqueidentifier NOT NULL,
    RequestedAtUtc datetimeoffset(7) NOT NULL,
    RequestMode tinyint NOT NULL,
    VerificationContractKey varbinary(512) NOT NULL,
    TargetCount int NOT NULL,
    CONSTRAINT PK_HVR PRIMARY KEY (RequestId),
    CONSTRAINT UQ_HVR_Count UNIQUE (RequestId, TargetCount),
    CONSTRAINT FK_HVR_User FOREIGN KEY (RequestedByUserId) REFERENCES dbo.LocalUser (UserId),
    CONSTRAINT CK_HVR_Id CHECK (RequestId <> '00000000-0000-0000-0000-000000000000'),
    CONSTRAINT CK_HVR_Time CHECK (DATEPART(TZOFFSET, RequestedAtUtc) = 0),
    CONSTRAINT CK_HVR_Mode CHECK (RequestMode IN (1,2)),
    CONSTRAINT CK_HVR_Contract CHECK (DATALENGTH(VerificationContractKey) BETWEEN 2 AND 512
        AND DATALENGTH(VerificationContractKey) % 2 = 0),
    CONSTRAINT CK_HVR_Count CHECK (TargetCount > 0)
);

-- The count FK and contiguous zero-based ordinals prevent appends to a complete request.
CREATE TABLE dbo.HistoricalVerificationTarget
(
    RequestId uniqueidentifier NOT NULL,
    TargetCount int NOT NULL,
    TargetOrdinal int NOT NULL,
    BatchOrdinal int NOT NULL,
    ResultId binary(32) NOT NULL,
    CONSTRAINT PK_HVT PRIMARY KEY (RequestId, TargetOrdinal),
    CONSTRAINT UQ_HVT_Result UNIQUE (RequestId, ResultId),
    CONSTRAINT FK_HVT_Request FOREIGN KEY (RequestId, TargetCount)
        REFERENCES dbo.HistoricalVerificationRequest (RequestId, TargetCount),
    CONSTRAINT FK_HVT_Result FOREIGN KEY (ResultId)
        REFERENCES dbo.OperationalMetricPublicationResultArchive (ResultId),
    CONSTRAINT CK_HVT_Target CHECK (TargetOrdinal >= 0 AND TargetOrdinal < TargetCount),
    CONSTRAINT CK_HVT_Batch CHECK (BatchOrdinal >= 0 AND BatchOrdinal <= TargetOrdinal)
);

-- FACTORYCONNECT MIGRATION BATCH --
CREATE TRIGGER dbo.TR_HVR_Immutable
ON dbo.HistoricalVerificationRequest
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted)
        THROW 51022, 'Verification requests cannot be updated or deleted.', 1;
END;
-- FACTORYCONNECT MIGRATION BATCH --
CREATE TRIGGER dbo.TR_HVT_Immutable
ON dbo.HistoricalVerificationTarget
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted)
        THROW 51023, 'Verification targets cannot be updated or deleted.', 1;
END;
