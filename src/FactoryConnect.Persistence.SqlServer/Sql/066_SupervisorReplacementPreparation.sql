-- Reviewed shadow transition history, not an effective quantity head.
CREATE TABLE dbo.SupervisorReplacementPreparation
(
    PreparationId uniqueidentifier NOT NULL CONSTRAINT PK_SupervisorReplacementPreparation PRIMARY KEY,
    OriginalPublicationId uniqueidentifier NOT NULL,
    CandidateId uniqueidentifier NOT NULL,
    PreviousPreparationId uniqueidentifier NULL,
    RevisionNumber int NOT NULL,
    MetricAggregationProcessorRowId bigint NOT NULL,
    AggregationPosition decimal(20,0) NOT NULL,
    SiteId nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
    OriginalGood bigint NOT NULL,
    OriginalRejected bigint NOT NULL,
    OriginalIdealCycleSeconds decimal(38,12) NOT NULL,
    ReplacementGood bigint NOT NULL,
    ReplacementRejected bigint NOT NULL,
    ReplacementIdealCycleSeconds decimal(38,12) NOT NULL,
    ReviewerUserId uniqueidentifier NOT NULL,
    ReviewReason nvarchar(2000) COLLATE Latin1_General_100_BIN2 NOT NULL,
    ReviewedAtUtc datetimeoffset(7) NOT NULL,
    CONSTRAINT UQ_SRP_RootPreparation UNIQUE (OriginalPublicationId, PreparationId),
    CONSTRAINT UQ_SRP_RootRevision UNIQUE (OriginalPublicationId, RevisionNumber),
    CONSTRAINT UQ_SRP_Predecessor UNIQUE (OriginalPublicationId, PreviousPreparationId),
    CONSTRAINT UQ_SRP_Candidate UNIQUE (CandidateId),
    CONSTRAINT FK_SRP_Candidate FOREIGN KEY (OriginalPublicationId, CandidateId)
        REFERENCES dbo.SupervisorPublicationReplacement (OriginalPublicationId, CandidateId),
    CONSTRAINT FK_SRP_Predecessor FOREIGN KEY (OriginalPublicationId, PreviousPreparationId)
        REFERENCES dbo.SupervisorReplacementPreparation (OriginalPublicationId, PreparationId),
    CONSTRAINT FK_SRP_Cut FOREIGN KEY (MetricAggregationProcessorRowId, AggregationPosition)
        REFERENCES dbo.MetricAggregationRevision (MetricAggregationProcessorRowId, Position),
    CONSTRAINT FK_SRP_Reviewer FOREIGN KEY (ReviewerUserId) REFERENCES dbo.LocalUser(UserId),
    CONSTRAINT CK_SRP_Revision CHECK (RevisionNumber > 0),
    CONSTRAINT CK_SRP_OriginalQuantity CHECK
        (OriginalGood >= 0 AND OriginalRejected >= 0 AND OriginalGood <= 2147483647 - OriginalRejected),
    CONSTRAINT CK_SRP_ReplacementQuantity CHECK
        (ReplacementGood >= 0 AND ReplacementRejected >= 0 AND ReplacementGood <= 2147483647 - ReplacementRejected),
    CONSTRAINT CK_SRP_Cycles CHECK (OriginalIdealCycleSeconds > 0 AND ReplacementIdealCycleSeconds > 0),
    CONSTRAINT CK_SRP_Reason CHECK (LEN(LTRIM(RTRIM(ReviewReason))) > 0),
    CONSTRAINT CK_SRP_Utc CHECK (DATEPART(TZOFFSET, ReviewedAtUtc) = 0)
);
