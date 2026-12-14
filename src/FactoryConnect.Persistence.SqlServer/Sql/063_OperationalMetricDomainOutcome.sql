ALTER TABLE dbo.OperationalMetricPublicationResultArchive DROP CONSTRAINT CK_OMPRA_StatusReason;
ALTER TABLE dbo.OperationalMetricProjection DROP CONSTRAINT
    CK_OperationalMetricProjection_ReasonCode,
    CK_OperationalMetricProjection_StatusShape,
    CK_OMP_FormatPolicy;

-- FACTORYCONNECT MIGRATION BATCH --
ALTER TABLE dbo.OperationalMetricPublicationResultArchive WITH CHECK ADD
    CONSTRAINT CK_OMPRA_StatusReason CHECK
        ((Status = 0 AND ReasonCode IS NULL)
         OR (Status = 1 AND ReasonCode IS NOT NULL AND ReasonCode IN (2,3,4,6,7))
         OR (Status = 2 AND ReasonCode IS NOT NULL AND ReasonCode IN (0,1,5)));

ALTER TABLE dbo.OperationalMetricProjection WITH CHECK ADD
    CONSTRAINT CK_OperationalMetricProjection_ReasonCode CHECK
        (ReasonCode IS NULL OR ReasonCode IN (0,1,2,3,4,5,6,7)),
    CONSTRAINT CK_OperationalMetricProjection_StatusShape CHECK
        ((Status = 0 AND MetricValue IS NOT NULL
          AND DATALENGTH(MetricValue) > 0
          AND ReasonCode IS NULL AND ReasonOperandName IS NULL)
         OR (Status IN (1,2) AND MetricValue IS NULL
             AND ReasonCode IS NOT NULL
             AND ReasonCode IN (0,1,2,3,4,5,6,7)
             AND (ReasonOperandName IS NULL OR DATALENGTH(ReasonOperandName) > 0)
             AND (ReasonCode <> 7 OR (Status = 1 AND MetricKey = N'oee' AND ReasonOperandName IS NULL)))),
    CONSTRAINT CK_OMP_FormatPolicy CHECK
        ((PublicationFormatVersion = 1
          AND EvaluationPolicyId IS NULL AND ContainmentResultId IS NULL
          AND ConflictWitnessId IS NULL
          AND (ReasonCode IS NULL OR ReasonCode IN (0,1,2,3,4,5,7)))
         OR (PublicationFormatVersion = 2
             AND EvaluationPolicyId IS NOT NULL
             AND EvaluationPolicyId = N'availability-scope-containment/1'
             AND ContainmentResultId IS NOT NULL));
