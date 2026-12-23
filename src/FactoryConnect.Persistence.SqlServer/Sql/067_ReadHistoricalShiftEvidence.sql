CREATE TYPE dbo.ExactShiftRequest AS TABLE
(
    SiteId nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
    ScheduleAssignmentId nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
    ShiftId nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
    StartsAtUtc datetimeoffset(7) NOT NULL,
    EndsAtUtc datetimeoffset(7) NOT NULL
);

EXEC(N'
CREATE PROCEDURE dbo.ReadHistoricalShiftEvidence
    @ProcessorRowId bigint,
    @StreamRowId bigint,
    @ThroughPosition decimal(20,0),
    @AfterPosition decimal(20,0),
    @BatchSize int,
    @ExactShifts dbo.ExactShiftRequest READONLY,
    @PlannedDurationOnly bit,
    @DurationPlanned nvarchar(256) = NULL,
    @DurationRunning nvarchar(256) = NULL,
    @DurationIdle nvarchar(256) = NULL,
    @DurationStopped nvarchar(256) = NULL,
    @DurationAlarm nvarchar(256) = NULL,
    @DurationOffline nvarchar(256) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    IF @BatchSize IS NULL OR @BatchSize < 1 OR @BatchSize > 2048
        THROW 50001, ''Invalid historical page size.'', 1;
    IF (SELECT COUNT_BIG(*) FROM @ExactShifts) > 128
        THROW 50002, ''Invalid exact shift batch.'', 1;
    SELECT TOP (@BatchSize) c.MetricInputFactRowId, c.Position
    INTO #HistoricalPageKeys
    FROM dbo.MetricAggregationContribution c
    JOIN dbo.MetricInputFact f ON f.MetricInputFactRowId = c.MetricInputFactRowId
    JOIN dbo.MetricInputStream s ON s.MetricInputStreamRowId = f.MetricInputStreamRowId
    WHERE c.MetricAggregationProcessorRowId = @ProcessorRowId
      AND c.MetricInputStreamRowId = @StreamRowId
      AND c.Position <= @ThroughPosition AND c.Position > @AfterPosition
      AND (@PlannedDurationOnly = 0 OR (f.IsPlannedProductionTime = 1
           AND f.MetricInputKey IN (@DurationPlanned, @DurationRunning, @DurationIdle,
               @DurationStopped, @DurationAlarm, @DurationOffline)))
      AND EXISTS (SELECT 1 FROM @ExactShifts sh
          WHERE sh.SiteId = f.OccurrenceSiteId
          AND sh.ScheduleAssignmentId = f.OccurrenceShiftScheduleAssignmentId
          AND sh.ShiftId = f.OccurrenceShiftId
          AND sh.StartsAtUtc = f.OccurrenceStartsAtUtc
          AND sh.EndsAtUtc = f.OccurrenceEndsAtUtc)
    ORDER BY c.Position ASC;
    SELECT s.MachineId, s.StreamKey, f.Position, f.FactId, f.MetricInputKey, f.MetricValue, f.Unit, f.StartsAtUtc, f.EndsAtUtc, f.CompanyId, f.SiteId, f.ProductionLineId, f.MachineId, f.ShiftId, f.ShiftScheduleAssignmentId, f.ProductionContextAssignmentId, f.ProductionOrderId, f.OperationId, f.PartId, f.OperatorId, f.IsPlannedProductionTime, f.PlannedProductionScheduleAssignmentId, f.SourceContextualizedActivityIntervalId, f.SourceEligibilityIntervalId, f.SourceQuantityEvidenceId, f.OccurrenceSiteId, f.OccurrenceShiftScheduleAssignmentId, f.OccurrenceShiftId, f.OccurrenceStartsAtUtc, f.OccurrenceEndsAtUtc, f.ProductionDaySiteId, f.ProductionBusinessDate, p.Position
    FROM #HistoricalPageKeys p
    JOIN dbo.MetricInputFact f ON f.MetricInputFactRowId = p.MetricInputFactRowId
    JOIN dbo.MetricInputStream s ON s.MetricInputStreamRowId = f.MetricInputStreamRowId;
END;
');
