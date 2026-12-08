-- Explicit grants only. No inferred or blanket access is seeded.
-- Machine identities will be bound to the organization machine master
-- before assignment endpoints are enabled.
CREATE TABLE dbo.AdministrationUserMachine
(
    UserId uniqueidentifier NOT NULL CONSTRAINT FK_AdministrationUserMachine_UserId REFERENCES dbo.LocalUser(UserId),
    MachineId uniqueidentifier NOT NULL,
    GrantedByUserId uniqueidentifier NOT NULL CONSTRAINT FK_AdministrationUserMachine_GrantedByUserId REFERENCES dbo.LocalUser(UserId),
    GrantedAtUtc datetime2(7) NOT NULL CONSTRAINT DF_AdministrationUserMachine_Granted DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_AdministrationUserMachine PRIMARY KEY (UserId, MachineId),
    CONSTRAINT CK_AdministrationUserMachine_Machine CHECK (MachineId <> '00000000-0000-0000-0000-000000000000')
);
CREATE INDEX IX_AdministrationUserMachine_Machine
    ON dbo.AdministrationUserMachine (MachineId, UserId);
