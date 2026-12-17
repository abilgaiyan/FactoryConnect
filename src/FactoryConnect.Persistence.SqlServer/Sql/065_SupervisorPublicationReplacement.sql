-- Non-effective correction lineage. No accepted production or source position is allocated.
CREATE TABLE dbo.SupervisorPublicationReplacement
(
    CandidateId uniqueidentifier NOT NULL CONSTRAINT PK_SupervisorPublicationReplacement PRIMARY KEY,
    OriginalPublicationId uniqueidentifier NOT NULL,
    PreviousCandidateId uniqueidentifier NULL,
    RevisionNumber int NOT NULL,
    GoodQuantity bigint NOT NULL,
    RejectedQuantity bigint NOT NULL,
    IdealCycleSeconds decimal(38,12) NOT NULL,
    ActorUserId uniqueidentifier NOT NULL,
    Reason nvarchar(2000) COLLATE Latin1_General_100_BIN2 NOT NULL,
    RecordedAtUtc datetimeoffset(7) NOT NULL,
    CONSTRAINT FK_SPR_Original FOREIGN KEY (OriginalPublicationId)
        REFERENCES dbo.SupervisorAcceptedShiftProduction(PublicationId),
    CONSTRAINT FK_SPR_Actor FOREIGN KEY (ActorUserId) REFERENCES dbo.LocalUser(UserId),
    CONSTRAINT UQ_SPR_RootCandidate UNIQUE (OriginalPublicationId, CandidateId),
    CONSTRAINT UQ_SPR_RootRevision UNIQUE (OriginalPublicationId, RevisionNumber),
    CONSTRAINT UQ_SPR_Predecessor UNIQUE (OriginalPublicationId, PreviousCandidateId),
    CONSTRAINT FK_SPR_Predecessor FOREIGN KEY (OriginalPublicationId, PreviousCandidateId)
        REFERENCES dbo.SupervisorPublicationReplacement(OriginalPublicationId, CandidateId),
    CONSTRAINT CK_SPR_Revision CHECK (RevisionNumber > 0),
    CONSTRAINT CK_SPR_Quantity CHECK
        (GoodQuantity >= 0 AND RejectedQuantity >= 0 AND GoodQuantity <= 2147483647 - RejectedQuantity),
    CONSTRAINT CK_SPR_Cycle CHECK (IdealCycleSeconds > 0),
    CONSTRAINT CK_SPR_Reason CHECK (LEN(LTRIM(RTRIM(Reason))) > 0),
    CONSTRAINT CK_SPR_Utc CHECK (DATEPART(TZOFFSET, RecordedAtUtc) = 0)
);
