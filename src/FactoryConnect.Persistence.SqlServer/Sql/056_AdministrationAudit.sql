CREATE TABLE dbo.AdministrationAudit
(
    AuditId bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AdministrationAudit PRIMARY KEY,
    OccurredAtUtc datetime2(7) NOT NULL CONSTRAINT DF_AdministrationAudit_Occurred DEFAULT SYSUTCDATETIME(),
    ActorUserId uniqueidentifier NOT NULL REFERENCES dbo.LocalUser(UserId),
    ActionCode nvarchar(32) NOT NULL,
    RoleId uniqueidentifier NOT NULL REFERENCES dbo.AdministrationRole(RoleId),
    TargetUserId uniqueidentifier NULL REFERENCES dbo.LocalUser(UserId),
    Details nvarchar(512) NOT NULL
);
