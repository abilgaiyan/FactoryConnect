# Local retained-evidence OEE processing

Use a restored development database only. Stop other Edge hosts targeting that database before starting this launcher. Do not reset checkpoints or reuse synthetic quantity evidence.

The launcher discovers scripts/dev/oee-processing.settings.json or accepts OeeProcessingSettingsPath. The file is a flat JSON object of string-valued environment configuration keys. Copy the actual commissioned runtime settings, not example machine IDs or dates.

Required configuration groups:
- MTConnect__Machines__: retain the commissioned machine IDs, device keys and activity stream identities.
- ProductionProcessing__: retain BatchSize, PollingInterval, RosterMaterialization, ShiftSchedules and Machines. Each machine must retain CompanyId, SiteId, ProductionLineId, ActivityStreamKey, Contexts and PlannedProduction or PlannedProductionAssignments. Set QuantityStreamKey to supervisor-production-quantity explicitly for each admitted machine.
- ObservationProcessing__, CurrentMachineState__, MetricAggregation__, OperationalMetrics__: retain existing processor identities, mappings and aggregation scopes.

Preserve effective dates, assignment IDs, break windows and production context boundaries. The launcher supplies SQL connection settings and disables live acquisition and synthetic quantity processing. Do not include credentials in the settings file.

Before enabling supervisor processing, verify that no canonical CNC quantity facts overlap the admitted supervisor production population. A separate stream and checkpoint alone do not prove non-overlap. Until this check is completed, do not start the worker against retained production evidence.

Run Start-FactoryConnectWritableDev.ps1 after configuration. Confirm the worker is running, then compare a completed shift's published quantity, frozen ideal time and canonical reporting operands. A launched process is not proof of successful processing.
