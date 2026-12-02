-- Operational completion history only; not canonical production or OEE evidence.
IF OBJECT_ID(N'dbo.SupervisorShiftCompletion', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SupervisorShiftCompletion
    (
        CompletionRevisionId uniqueidentifier NOT NULL,
        MachineId uniqueidentifier NOT NULL,
        ShiftScheduleAssignmentId nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
        ShiftId nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
        ShiftStartsAtUtc datetimeoffset(7) NOT NULL,
        ShiftEndsAtUtc datetimeoffset(7) NOT NULL,
        RevisionNumber int NOT NULL,
        IsCompleted bit NOT NULL,
        RecordedBy nvarchar(200) NOT NULL,
        RecordedAtUtc datetimeoffset(7) NOT NULL,
        Reason nvarchar(2000) NULL,
        CONSTRAINT PK_SupervisorShiftCompletion PRIMARY KEY (CompletionRevisionId),
        CONSTRAINT UQ_SupervisorShiftCompletion_Revision UNIQUE
            (MachineId, ShiftScheduleAssignmentId, ShiftId, ShiftStartsAtUtc, ShiftEndsAtUtc, RevisionNumber),
        CONSTRAINT CK_SupervisorShiftCompletion_Revision CHECK
            (RevisionNumber >= 1 AND (RevisionNumber % 2 = 1 AND IsCompleted = 1 OR RevisionNumber % 2 = 0 AND IsCompleted = 0)),
        CONSTRAINT CK_SupervisorShiftCompletion_Reason CHECK
            (IsCompleted = 1 OR (Reason IS NOT NULL AND LEN(LTRIM(RTRIM(Reason))) > 0)),
        CONSTRAINT CK_SupervisorShiftCompletion_Interval CHECK
            (ShiftEndsAtUtc > ShiftStartsAtUtc AND ShiftEndsAtUtc <= DATEADD(DAY, 1, ShiftStartsAtUtc)
             AND RecordedAtUtc >= ShiftEndsAtUtc),
        CONSTRAINT CK_SupervisorShiftCompletion_Utc CHECK
            (DATEPART(TZOFFSET, ShiftStartsAtUtc) = 0 AND DATEPART(TZOFFSET, ShiftEndsAtUtc) = 0
             AND DATEPART(TZOFFSET, RecordedAtUtc) = 0),
        CONSTRAINT CK_SupervisorShiftCompletion_Required CHECK
            (LEN(LTRIM(RTRIM(ShiftScheduleAssignmentId))) > 0 AND LEN(LTRIM(RTRIM(ShiftId))) > 0
             AND LEN(LTRIM(RTRIM(RecordedBy))) > 0)
    );
END;
