CREATE TABLE dbo.AdministrationUserAudit
(
    AuditId bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AdministrationUserAudit PRIMARY KEY,
    OccurredAtUtc datetime2(7) NOT NULL CONSTRAINT DF_AdministrationUserAudit_Occurred DEFAULT SYSUTCDATETIME(),
    ActorUserId uniqueidentifier NOT NULL CONSTRAINT FK_AdministrationUserAudit_Actor REFERENCES dbo.LocalUser(UserId),
    TargetUserId uniqueidentifier NOT NULL CONSTRAINT FK_AdministrationUserAudit_Target REFERENCES dbo.LocalUser(UserId),
    ActionCode nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
    PreviousRole nvarchar(32) COLLATE Latin1_General_100_BIN2 NULL,
    NewRole nvarchar(32) COLLATE Latin1_General_100_BIN2 NULL,
    PreviousIsActive bit NULL,
    NewIsActive bit NULL,
    CONSTRAINT CK_AdministrationUserAudit_Action CHECK
    (
        (ActionCode = N'UserCreated' AND PreviousRole IS NULL AND PreviousIsActive IS NULL AND NewRole IS NOT NULL AND NewIsActive IS NOT NULL)
        OR (ActionCode = N'AccessChanged' AND PreviousRole IS NOT NULL AND PreviousIsActive IS NOT NULL AND NewRole IS NOT NULL AND NewIsActive IS NOT NULL)
        OR (ActionCode = N'PasswordReset' AND PreviousRole IS NULL AND PreviousIsActive IS NULL AND NewRole IS NULL AND NewIsActive IS NULL)
    )
);
CREATE INDEX IX_AdministrationUserAudit_Target ON dbo.AdministrationUserAudit (TargetUserId, AuditId DESC);
