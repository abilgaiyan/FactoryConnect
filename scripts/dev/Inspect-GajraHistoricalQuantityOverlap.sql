-- Read-only diagnostic; keep Edge stopped and verify the local SQL instance.
SET NOCOUNT ON;
IF DB_NAME() <> N'FactoryConnect_V1_Gajra_Work'
    THROW 50000, 'Select the restored Gajra work database explicitly.', 1;

SELECT p.PublicationId, p.SupervisorSourcePosition, p.ShiftId,
       p.ShiftStartsAtUtc, p.ShiftEndsAtUtc, p.AcceptedProducedQuantity,
       f.Position, f.FactId, f.MetricInputKey, f.MetricValue, f.Unit,
       f.SourceQuantityEvidenceId, f.StartsAtUtc, f.EndsAtUtc,
       f.OccurrenceStartsAtUtc, f.OccurrenceEndsAtUtc
FROM dbo.SupervisorAcceptedShiftProduction p
LEFT JOIN dbo.MetricInputFact f ON f.MachineId = p.MachineId
    AND ((f.OccurrenceStartsAtUtc = p.ShiftStartsAtUtc
          AND f.OccurrenceEndsAtUtc = p.ShiftEndsAtUtc)
         OR (f.StartsAtUtc < p.ShiftEndsAtUtc AND f.EndsAtUtc >= p.ShiftStartsAtUtc)
         OR f.SourceQuantityEvidenceId LIKE N'%' + CONVERT(nvarchar(36), p.PublicationId) + N'%')
    AND f.SourceQuantityEvidenceId IS NOT NULL
WHERE p.MachineId = '677b030b-1ede-4a67-82ae-6a494791357f'
ORDER BY p.SupervisorSourcePosition, f.Position;

-- Include facts without source identifiers: absence of a source ID is not proof of absence of quantity.
SELECT f.MachineId, f.MetricInputKey, f.Unit, COUNT_BIG(*) AS FactCount,
       COUNT_BIG(f.SourceQuantityEvidenceId) AS WithSourceIdentity,
       COUNT_BIG(TRY_CONVERT(decimal(28,12), f.MetricValue)) AS NumericValueCount,
       COUNT_BIG(f.MetricValue) - COUNT_BIG(TRY_CONVERT(decimal(28,12), f.MetricValue)) AS NonNumericValueCount,
       SUM(TRY_CONVERT(decimal(28,12), f.MetricValue)) AS DiagnosticValueSum
FROM dbo.MetricInputFact f
WHERE f.MachineId IN ('677b030b-1ede-4a67-82ae-6a494791357f',
                      'bfa0dc97-9a68-45ed-b189-1dacb7d863f0')
GROUP BY f.MachineId, f.MetricInputKey, f.Unit
ORDER BY f.MachineId, f.MetricInputKey, f.Unit;
-- Diagnostic sums are not authoritative OEE operands.
