CREATE TABLE dbo.PlanningScheduleRevision
(
    RevisionId uniqueidentifier NOT NULL CONSTRAINT PK_PlanningScheduleRevision PRIMARY KEY,
    SiteId uniqueidentifier NOT NULL CONSTRAINT FK_PlanningScheduleRevision_Site REFERENCES dbo.OrganizationSite(SiteId),
    EffectiveFrom date NOT NULL,
    RevisionNumber bigint NOT NULL,
    SchedulePayload nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
    RuntimeSnapshotPayload nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
    CreatedByUserId uniqueidentifier NOT NULL CONSTRAINT FK_PlanningScheduleRevision_User REFERENCES dbo.LocalUser(UserId),
    BootstrapSourceSha256 binary(32) NULL,
    CreatedAtUtc datetime2(7) NOT NULL,
    CONSTRAINT UQ_PlanningScheduleRevision_SiteNumber UNIQUE (SiteId, RevisionNumber),
    CONSTRAINT CK_PlanningScheduleRevision_Number CHECK (RevisionNumber > 0)
);
CREATE INDEX IX_PlanningScheduleRevision_SiteDate ON dbo.PlanningScheduleRevision (SiteId, EffectiveFrom, RevisionNumber);
CREATE UNIQUE INDEX UX_PlanningScheduleRevision_BootstrapSite
    ON dbo.PlanningScheduleRevision (SiteId)
    WHERE BootstrapSourceSha256 IS NOT NULL;

-- Commissioning data belongs to the existing machine identity, not the durable cursor.
ALTER TABLE dbo.OrganizationMachine ADD AcquisitionMasterPayload nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL;

-- Initial commissioning receipt: actor and time are retained with the machine.
ALTER TABLE dbo.OrganizationMachine ADD
    AcquisitionCommissionedByUserId uniqueidentifier NULL
        CONSTRAINT FK_OrganizationMachine_AcquisitionActor REFERENCES dbo.LocalUser(UserId),
    AcquisitionCommissionedAtUtc datetime2(7) NULL;

-- Signal commissioning retains the original stream identity in the versioned payload.
ALTER TABLE dbo.OrganizationMachine ADD
    SignalMasterPayload nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
    SignalCommissionedByUserId uniqueidentifier NULL
        CONSTRAINT FK_OrganizationMachine_SignalActor REFERENCES dbo.LocalUser(UserId),
    SignalCommissionedAtUtc datetime2(7) NULL;

ALTER TABLE dbo.OrganizationMachine ADD
    QuantityMasterPayload nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
    QuantityCommissionedByUserId uniqueidentifier NULL CONSTRAINT FK_OrganizationMachine_QuantityActor REFERENCES dbo.LocalUser(UserId),
    QuantityCommissionedAtUtc datetime2(7) NULL;

-- Counter binding is independent of acquisition and production checkpoints.
ALTER TABLE dbo.OrganizationMachine ADD
    CncCounterBindingPayload nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
    CncCounterCommissionedByUserId uniqueidentifier NULL CONSTRAINT FK_OrganizationMachine_CncCounterActor REFERENCES dbo.LocalUser(UserId),
    CncCounterCommissionedAtUtc datetime2(7) NULL;

ALTER TABLE dbo.OrganizationMachine ADD
    ProductionContextPayload nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
    ProductionContextCommissionedByUserId uniqueidentifier NULL CONSTRAINT FK_OrganizationMachine_ContextActor REFERENCES dbo.LocalUser(UserId),
    ProductionContextCommissionedAtUtc datetime2(7) NULL;
