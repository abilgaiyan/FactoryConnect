-- No event means queued. Sequence, not wall-clock time, orders each request.
-- Completion describes execution only. Result authority stays in the attempt store.
CREATE TABLE dbo.HistoricalVerificationLifecycle
(
    RequestId uniqueidentifier NOT NULL,
    EventNumber int NOT NULL,
    ExecutionState tinyint NOT NULL,
    RecordedAtUtc datetimeoffset(7) NOT NULL,
    CancellationUserId uniqueidentifier NULL,
    CONSTRAINT PK_HVL PRIMARY KEY (RequestId, EventNumber),
    CONSTRAINT FK_HVL_Request FOREIGN KEY (RequestId) REFERENCES dbo.HistoricalVerificationRequest (RequestId),
    CONSTRAINT FK_HVL_User FOREIGN KEY (CancellationUserId) REFERENCES dbo.LocalUser (UserId),
    CONSTRAINT CK_HVL_Number CHECK (EventNumber > 0),
    CONSTRAINT CK_HVL_State CHECK (ExecutionState IN (1,2,3,4,5)),
    CONSTRAINT CK_HVL_Time CHECK (DATEPART(TZOFFSET, RecordedAtUtc) = 0)
);

-- FACTORYCONNECT MIGRATION BATCH --
CREATE TRIGGER dbo.TR_HVL_Immutable
ON dbo.HistoricalVerificationLifecycle
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted)
        THROW 51024, 'Verification lifecycle events cannot be updated or deleted.', 1;
END;
