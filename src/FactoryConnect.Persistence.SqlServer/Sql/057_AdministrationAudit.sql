CREATE TABLE dbo.AdministrationAudit
(
    AuditId bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AdministrationAudit PRIMARY KEY,
    OccurredAtUtc datetime2(7) NOT NULL CONSTRAINT DF_AdministrationAudit_Occurred DEFAULT SYSUTCDATETIME(),
    ActorUserId uniqueidentifier NOT NULL CONSTRAINT FK_AdministrationAudit_ActorUserId REFERENCES dbo.LocalUser(UserId),
    ActionCode nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
    RoleId uniqueidentifier NOT NULL CONSTRAINT FK_AdministrationAudit_RoleId REFERENCES dbo.AdministrationRole(RoleId),
    TargetUserId uniqueidentifier NULL CONSTRAINT FK_AdministrationAudit_TargetUserId REFERENCES dbo.LocalUser(UserId),
    Details nvarchar(512) COLLATE Latin1_General_100_BIN2 NOT NULL
);
