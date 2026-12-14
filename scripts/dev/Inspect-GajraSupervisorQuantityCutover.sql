-- Read-only evidence inventory for the explicitly selected restored local database.
SET NOCOUNT ON;
IF DB_NAME() <> N'FactoryConnect_V1_Gajra_Work'
    THROW 50000, 'Select the restored Gajra work database explicitly.', 1;

DECLARE @machines TABLE (MachineId uniqueidentifier PRIMARY KEY);
INSERT @machines VALUES ('677b030b-1ede-4a67-82ae-6a494791357f'),
                        ('bfa0dc97-9a68-45ed-b189-1dacb7d863f0');

SELECT DB_NAME() AS DatabaseName;
SELECT p.*, ps.ReceiptId AS LinkedReceiptId,
       q.QualificationDecision, q.ProducedQuantity AS QualifiedProducedQuantity,
       q.GoodQuantity AS QualifiedGoodQuantity, q.RejectedQuantity AS QualifiedRejectedQuantity,
       h.CompletionRevisionId AS MatchingCompletionRevisionId,
       h.IsCompleted, s.EvidenceId AS FrozenEvidenceId,
       s.GoodQuantity AS FrozenGoodQuantity, s.RejectedQuantity AS FrozenRejectedQuantity,
       s.IdealCycleSeconds AS FrozenIdealCycleSeconds
FROM dbo.SupervisorAcceptedShiftProduction p
JOIN @machines m ON m.MachineId = p.MachineId
LEFT JOIN dbo.SupervisorAcceptedShiftProductionSource ps ON ps.PublicationId = p.PublicationId
LEFT JOIN dbo.SupervisorProductionQualificationReceipt q ON q.ReceiptId = ps.ReceiptId
LEFT JOIN dbo.SupervisorShiftCompletion h ON h.CompletionRevisionId = p.PublicationId
LEFT JOIN dbo.SupervisorCompletionEvidence s ON s.CompletionRevisionId = h.CompletionRevisionId
    AND s.EvidenceId = q.EvidenceId
ORDER BY p.MachineId, p.PublicationId;

SELECT c.* FROM dbo.ObservationProcessingCheckpoint c
JOIN @machines m ON m.MachineId = c.MachineId;
SELECT p.* FROM dbo.MachineProductionEvidenceProfile p
JOIN @machines m ON m.MachineId = p.MachineId;
