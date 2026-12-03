-- Capture the exact approved inputs at completion; not a canonical publication.
CREATE TABLE dbo.SupervisorCompletionEvidence
(
    CompletionRevisionId uniqueidentifier NOT NULL,
    EntryId uniqueidentifier NOT NULL,
    EvidenceId uniqueidentifier NOT NULL,
    DecisionId uniqueidentifier NOT NULL,
    GoodQuantity bigint NOT NULL,
    RejectedQuantity bigint NOT NULL,
    IdealCycleSeconds decimal(38,12) NOT NULL,
    CONSTRAINT PK_SupervisorCompletionEvidence PRIMARY KEY (CompletionRevisionId),
    CONSTRAINT FK_SupervisorCompletionEvidence_Completion FOREIGN KEY (CompletionRevisionId)
        REFERENCES dbo.SupervisorShiftCompletion(CompletionRevisionId),
    CONSTRAINT CK_SupervisorCompletionEvidence_Quantity CHECK
        (GoodQuantity >= 0 AND RejectedQuantity >= 0 AND GoodQuantity <= 9223372036854775807 - RejectedQuantity),
    CONSTRAINT CK_SupervisorCompletionEvidence_Cycle CHECK (IdealCycleSeconds > 0)
);
