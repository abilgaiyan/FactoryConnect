CREATE TABLE dbo.OrganizationAudit
(
    AuditId bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_OrganizationAudit PRIMARY KEY,
    OccurredAtUtc datetime2(7) NOT NULL CONSTRAINT DF_OrganizationAudit_Occurred DEFAULT SYSUTCDATETIME(),
    ActorUserId uniqueidentifier NOT NULL CONSTRAINT FK_OrganizationAudit_ActorUserId REFERENCES dbo.LocalUser(UserId),
    EntityType nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
    EntityId uniqueidentifier NOT NULL,
    ActionCode nvarchar(16) COLLATE Latin1_General_100_BIN2 NOT NULL,
    ParentId uniqueidentifier NULL,
    Code nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    DisplayName nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
    IsActive bit NOT NULL,
    CONSTRAINT CK_OrganizationAudit_Type CHECK (EntityType IN (N'Company',N'Site',N'Department',N'ProductionLine',N'Machine')),
    CONSTRAINT CK_OrganizationAudit_Action CHECK (ActionCode IN (N'Create',N'Update'))
);
CREATE INDEX IX_OrganizationAudit_Entity ON dbo.OrganizationAudit (EntityType,EntityId,AuditId DESC);
