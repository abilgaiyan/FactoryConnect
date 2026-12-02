-- Permit original approved declarations to be independently qualified.
-- This migration does not qualify or publish any existing declaration.
ALTER TABLE dbo.SupervisorProductionQualificationReceipt
DROP CONSTRAINT CK_SupervisorProductionQualificationReceipt_Source;
ALTER TABLE dbo.SupervisorProductionQualificationReceipt WITH CHECK
ADD CONSTRAINT CK_SupervisorProductionQualificationReceipt_Source CHECK
    (EvidenceKind IN (N'CncCounter', N'SupervisorRevision', N'SupervisorEntry'));
