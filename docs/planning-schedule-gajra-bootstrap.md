# Gajra planning master bootstrap — PR 502

## Upgrade behavior

Use the deployed, operator-confirmed JSON configuration as the source, not a hardcoded customer seed or development sample. Enable import explicitly for the Gajra site only. Fresh installations must not receive Gajra data. No production import is authorized by this document.

The current captured inventory reads ProductionProcessing:ShiftSchedules and planned-production BreakWindows (including machine and assignment scopes). Captured configuration is not proof of runtime activation. Obtain the actual deployed files and verify their effective configuration before importing.

## Implementation and acceptance

1. Resolve the existing SQL OrganizationSite identity and authorized administrator; do not create guessed identities.
2. Preview the exact source file digest, shift IDs, assignment IDs, site/line/machine scopes, time zones, effective ranges, local times and break day offsets. Do not expose unrelated configuration or secrets.
3. Compare the source with the SQL schedule model. The payload now supports shift and assignment GUIDs, line and machine scopes, time zone, effective start/end dates and explicit break start-day offsets. Break ownership is represented by the containing shift. Actual commissioned identifier types, assignment precedence, break ownership and date-boundary semantics still require verification; reject unsupported mappings rather than flattening or inferring them.
4. Validate overnight windows and overlap within the correct scope. Preserve distinct effective periods and original identities. Require explicit confirmation of the import preview.
5. Persist the baseline and import receipt atomically, including actor, timestamp and revision identities. The current receipt hashes the explicitly mapped document; retaining the original deployed-file digest is still required. Repeating an identical import must be a no-op; changed source or existing edited masters must not be overwritten. Test concurrent retries.
6. After import, the master screen must list SQL-backed shifts and breaks immediately. Keep captured-file inventory available as a clearly labeled diagnostic view until runtime cutover.
7. Saved site snapshots now resolve by latest eligible effective date and highest site revision number for that date. This is not yet machine-scope resolution or runtime activation. Runtime cutover is separate: compare future occurrence and planned-break results against the existing configuration; retain historical rosters, OEE evidence and original files. Do not activate SQL schedules merely by saving/importing.
8. Before Gajra deployment, test on an isolated restored database with sanitized copies of the actual configuration. Verify no customer seed on a clean installation, invalid mapping rollback, repeated import, existing revision protection, and UI visibility. Back up production configuration and database before any separately authorized deployment.

## Open inputs

Actual deployed Gajra JSON files, authoritative site mapping and effective dates are not yet verified. No shift timings or break durations are assumed.
