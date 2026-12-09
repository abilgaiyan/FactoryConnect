CREATE TABLE dbo.PlanningScheduleRevision
(
    RevisionId uniqueidentifier NOT NULL CONSTRAINT PK_PlanningScheduleRevision PRIMARY KEY,
    SiteId uniqueidentifier NOT NULL CONSTRAINT FK_PlanningScheduleRevision_Site REFERENCES dbo.OrganizationSite(SiteId),
    EffectiveFrom date NOT NULL,
    SchedulePayload nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
    CreatedByUserId uniqueidentifier NOT NULL CONSTRAINT FK_PlanningScheduleRevision_User REFERENCES dbo.LocalUser(UserId),
    BootstrapSourceSha256 binary(32) NULL,
    CreatedAtUtc datetime2(7) NOT NULL
);
CREATE INDEX IX_PlanningScheduleRevision_SiteDate ON dbo.PlanningScheduleRevision (SiteId, EffectiveFrom, RevisionId);
CREATE UNIQUE INDEX UX_PlanningScheduleRevision_BootstrapSite
    ON dbo.PlanningScheduleRevision (SiteId)
    WHERE BootstrapSourceSha256 IS NOT NULL;
