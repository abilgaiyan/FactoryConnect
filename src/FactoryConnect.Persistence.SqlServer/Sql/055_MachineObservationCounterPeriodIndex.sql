CREATE NONCLUSTERED INDEX IX_MachineObservation_CounterPeriod
ON dbo.MachineObservation (MachineId, StreamKeyBinary, ObservedAt, Position)
INCLUDE (Source, Address);
