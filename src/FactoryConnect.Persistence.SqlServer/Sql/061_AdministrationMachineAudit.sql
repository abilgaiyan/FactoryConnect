CREATE TABLE dbo.AdministrationMachineAudit
(
    AuditId bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AdministrationMachineAudit PRIMARY KEY,
    OccurredAtUtc datetime2(7) NOT NULL CONSTRAINT DF_AdministrationMachineAudit_Occurred DEFAULT SYSUTCDATETIME(),
    ActorUserId uniqueidentifier NOT NULL CONSTRAINT FK_AdministrationMachineAudit_ActorUserId REFERENCES dbo.LocalUser(UserId),
    TargetUserId uniqueidentifier NOT NULL CONSTRAINT FK_AdministrationMachineAudit_TargetUserId REFERENCES dbo.LocalUser(UserId),
    MachineId uniqueidentifier NOT NULL CONSTRAINT FK_AdministrationMachineAudit_MachineId REFERENCES dbo.OrganizationMachine(MachineId),
    IsAssigned bit NOT NULL
);
CREATE INDEX IX_AdministrationMachineAudit_Target ON dbo.AdministrationMachineAudit (TargetUserId,AuditId DESC);
