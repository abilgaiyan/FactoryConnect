# Minimum production configuration contract (V1)

FC-PERF-03E.9E.9 — audit baseline `cfc53d06` (2026-12-29).
This contract covers the release-managed Windows Edge/API/Dashboard deployment,
not development startup, independent acquisition bootstrap, or a different
FactoryConnect version. It is a configuration contract, not production acceptance.

## Choose a commissioning profile

Keep the three installed files under `<InstallRoot>/config`:
`edge.production.json`, `api.production.json`, and `dashboard.production.json`.
The existing deployment package, manifest and ownership workflow are unchanged.

| Profile | Source |
| --- | --- |
| Existing static commissioning | [Release templates](../../config/templates/); existing installations remain compatible. |
| SQL-authoritative acquisition inventory and reporting discovery | [Combined example files](../../config/examples/sql-authoritative-inventory/); explicit opt-in for a qualified commissioned site. |

The combined examples are repository commissioning references, not automatically
installed package templates. They deliberately omit the redundant acquisition
inventories and Dashboard sources. They are NOT ready-to-run files: replace all
placeholders with approved values and merge/copy the complete site's actual
processing, schedule, mapping and security configuration. The one Edge machine
entry and empty shift-schedule array are the existing template shape only,
not an assertion that one machine or an empty schedule is correct.

No automatic conversion is performed. Never overwrite a working site's JSON
with an example. Preserve a protected compatible backup, including any legacy
overrides, before authorizing a configuration change.

## 1. Necessary site configuration

These fields remain explicit in the SQL-inventory profile:

| Component | Setting or authority | Reason |
| --- | --- | --- |
| Edge and API | `Persistence.Provider = SqlServer` | Release deployment validates the SQL provider; application development defaults are InMemory. |
| Edge and API | `PersistenceProviders.SqlServer.ConnectionString` | Protected site/runtime SQL identities, database and permissions. Local authentication uses the API's configured SQL connection; migration execution uses the Edge configuration. |
| API and Dashboard | `Urls` | Exactly one commissioned HTTP/HTTPS address per component, with the site's network policy. |
| Dashboard | `Dashboard.ReportingApiBaseAddress` | Approved API origin; must match installed API origin for authenticated SQL-mode isolated restart. |
| Edge and API | `Edge.SqlAcquisitionInventoryEnabled` / `Api.SqlAcquisitionInventoryEnabled` | Explicit JSON true selects SQL authority; false/absent retains static list requirement. |
| Edge and API | respective `OrganizationSiteId` | Non-empty commissioned organization site GUID, not an invented identifier or an arbitrary legacy processing SiteId. |
| Edge and API | `MTConnect.PollingInterval` | Positive technical interval required by both the SQL acquisition loader and deployment validators. The 1-second example is not a universal site default. |
| Dashboard | `Dashboard.SqlReportingSourcesEnabled` | Explicit JSON true selects authenticated SQL sources. |
| API | `Administration.EnforceMachineAccess = true` | Required for SQL reporting discovery; configure actual role permissions and organization scope in SQL. |
| Dashboard | `Administration.EnforceMachineAccess = true` | Explicit companion security requirement in the combined example; fail closed if the upstream scope does not enforce access. |
| Edge | `ProductionProcessing.Machines` and commissioned processing bindings | Current deployment validators still require machine, activity/quantity stream, company/site and production-line identities. Retain actual schedules, mappings, quantity/context configuration and evaluation policy. |

The example uses the same organization site placeholder for API and Edge and the
same API URL placeholder value for API bind address and Dashboard upstream.
Replace consistently for the illustrated single-site topology. A wildcard bind
or different topology needs the actual resolved API origin; do not widen access
for convenience. The connection placeholders intentionally do not imply that
every process must use the same credential. Verify the selected SQL instance,
database, runtime permissions and migration authority independently.

## 2. SQL-owned commissioning data

| Authority | Configuration decision |
| --- | --- |
| Active acquisition machines, CNC/MTConnect endpoints, device keys, initial sequence | Omit the duplicate API/Edge `MTConnect.Machines` lists only after qualifying SQL inventory. The loader resolves all active commissioned machines in the selected site. |
| Organization scope, labels and exact published reporting processors | Omit `Dashboard.Sources` only with SQL reporting mode and API enforcement. The returned set is authenticated-user scoped, not a global machine list. |
| Dashboard machine profiles | Retain static source bindings where profiles are configured. The source-less example deliberately has no profiles. |
| Planning, signal, quantity and production-context masters | Existing separate Edge SQL selectors remain explicit: `SqlPlanningEnabled`, `SqlSignalMastersEnabled`, `SqlQuantityMastersEnabled`, `SqlProductionContextsEnabled`. SQL contexts require SQL acquisition, planning and quantity authority. Do not enable these flags simply to shorten JSON. Preserve the site's independently qualified authority chain. |
| Planning business date | `Edge.SqlPlanningBusinessDate` is an explicit override when needed. Automatic selection requires a single eligible revision and unambiguous production-day boundaries. Do not persist a diagnostic date as a general default. |
| Durable acquisition checkpoints, completed publications, verification attempts | Never reset, import or rewrite on configuration conversion. They are runtime evidence, not configurable defaults. |

**Remaining boundary:** the fully SQL-commissioned processing workflow already
exists in development, but the production deploy/start/Edge-restart validators
still require `ProductionProcessing.Machines`. The combined example does not
claim to eliminate that last processing inventory or supply site-specific OEE
authority. Qualify the complete processing-authority chain before changing this
contract. Acquisition-only mode is separate; it intentionally omits downstream
processors, not a normal production OEE installation.

## 3. Application defaults — omit unless deliberately overridden

| Setting | Normal value/behavior |
| --- | --- |
| API `CurrentState.Freshness.MaximumCurrentAge` | 30 seconds |
| Edge `CurrentState.Freshness.MaximumCurrentAge` | 10 seconds |
| Dashboard `Dashboard.RequestTimeout` | 30 seconds |
| SQL provider `ReportingMode` | Omitted: optimized publication and status-aware downtime, no shadow comparison |
| SQL provider `Startup.LockTimeout` | 30 seconds |
| Edge packaged `ObservationProcessing`, `ProductionProcessing`, `MetricAggregation` batch and polling defaults | Batch size 100 and polling 1 second; do not repeat these technical values just to match application defaults. |
| Edge packaged `OperationalMetrics.PollingInterval` | 1 second |
| API `HistoricalVerification.Enabled` | Automatic discovery off unless explicitly activated |
| API automatic verification tuning, if enabled | `PollIntervalSeconds=30`, `DiscoveryLimit=128`, `BatchSize=32` |
| API administrator verification dispatcher | Registered for SQL Server; independent of automatic discovery, polls with a 5-second delay. Disabling automatic verification is not disabling administrator requests. |

Do not treat time-bounded roster materialization windows as timeless defaults:
the packaged Edge configuration includes a 2026-01-01 through 2027-01-01
(exclusive) window. Review the effective roster/processing authority and operating
dates; qualify rollover. Do not silently delete commissioning or processing
overrides because they are not in the minimum example.

## 4. Privileged activation is conditional, not a normal default

| Feature family | Required decision |
| --- | --- |
| Commissioning | Explicit API `Commissioning.Enabled` and read-only connection if using commissioning; retain existing access boundaries. |
| Supervisor standard profile | API `SupervisorLocal.EnableWrites` and `WriteConnectionString`; Dashboard `SupervisorLocal.EnableGateway`. Use the same-release candidate generator and explicit activation after SQL access and role validation. |
| Part/operation masters | Separate `LocalPartMaster` / `LocalOperationMaster` writer and gateway controls. Do not implicitly grant them via supervisor profile. |
| Authoritative production and quantity processing | Separate `SupervisorAuthoritativeProduction` choices, explicit evidence/processing authority and protected connection where required. |
| CNC shift evidence preview | Separate API `CncShiftPreview.Enabled`, read-only connection and Dashboard gateway; no default activation. |
| LAN access | Explicit `SupervisorOperationalAccess.EnableLanAccess`, trusted dashboard transport address and separate network/proxy qualification. Do not relax local/role access checks. |
| Initial administrator | Explicit `--create-admin` workflow and transient `FC_INITIAL_ADMIN_PASSWORD`; never put the password in the installed JSON or evidence. |

Use least-privilege SQL identities and existing authentication; a healthy HTTP
listener does not prove that permission checks are correct. Use trusted/HTTPS
connections, restrict config and backups, and do not commit secrets.

## 5. Advanced diagnostics, legacy compatibility and development-only settings

- `ReportingMode=Strict` or `Shadow` is an engineering comparison override.
  The old `ReportingPublishedCandidate`, `ReportingStatusAwareDowntime` and
  `ReportingShadowVerification` switches are compatibility inputs, not standard
  site configuration. Retain intentional combinations until reviewed; named
  mode cannot coexist with any legacy switch in any configuration source.
- Per-feature legacy SupervisorLocal writer pairs and gateway switches remain
  supported for compatibility and intentional policy differences; standard
  activation uses the shared profile. Do not automatically collapse overrides.
- `ReportingDiagnostics.Enabled`, `AcquisitionDiagnostics.Enabled`,
  automated verification tuning and resource/performance controls belong to
  controlled troubleshooting, not the baseline examples.
- `Edge.AcquisitionOnly`, `MTConnect.AcquisitionEnabled=false`, synthetic/demo
  inputs and legacy local OEE settings are recovery/test controls, not a way to
  qualify live production processing with suppressed acquisition.
- The writable development script's `SqlInstance`, `Database`, `ReportingOnly`,
  `SqlOeeProcessing`, `PlanningBusinessDate`, `ApplyPendingMigrations`, feature
  switches, dev UI, process-window and local-port parameters stay development
  controls. They are not required production site JSON keys. Keep local
  `development.settings.json` and `oee-processing.settings.json` out of a release.
- Deployment and component restart parameters for package/root, stabilization,
  health and shutdown timeouts are operation arguments, not additional
  commissioned variables. Retain ownership/intent barriers, expected machine and
  processor identity, and the transient `-SqlSourceSession` for SQL Dashboard restart.
- No legacy compatibility key is deleted in this audit. Removal would require
  a migration/compatibility decision and separate acceptance.

## 6. Simple deployment and qualification sequence

1. Choose and verify the release artifact, protect the configuration pair/three
   files and database backup, identify the actual SQL instance and site.
2. In a private staging directory, prepare the three site files. For an existing
   site, merge the reviewed SQL-mode differences into its existing files;
   preserve all unrelated settings. Do not apply repository examples directly to
   a commissioned installation. Confirm exact inventory, processing authority,
   organization scope and permissions before replacing any config.
3. Launch deployment from a clean production operator environment. The release
   scripts export file values as environment variables; other inherited keys and
   runtime defaults can still affect effective configuration. Review relevant
   process/user/machine environment keys (names only, never print credentials),
   remove stale diagnostic or conflicting aliases through approved operations,
   and do not reuse a writable development shell. This audit does not change
   environment precedence or add automatic environment cleanup.
4. Use the existing verified package deployer with its approved install root and
   package path. It stages the package, creates missing legacy site templates
   and stops for commissioning if necessary, validates installed JSON, then
   performs the governed migration/startup workflow. This is not a dry run.
   An AlreadyDeployed result is not a configuration reload. Coordinate changes
   across API, Edge and Dashboard; isolated restarts are not authorization to
   change the interdependent site/inventory mode. Use the existing ownership
   and reconciliation procedures, not manual process killing.
5. On the approved disposable restored clone, first qualify reporting and
   authenticated source equivalence with production CNC traffic isolated.
   Establish the baseline attempts and processing/stream checkpoints. Enable
   real acquisition only in a separately authorized environment, then compare
   stream identity, sequence continuity and actual persisted observations,
   including restart/recovery. Verify OEE status/values and downtime evidence,
   Supervisor entries and permissions, verification dispatch and reporting
   latency. Negative tests must cover missing/incomplete SQL commissioning,
   unauthorized machines and failed readiness. Do not reset DB evidence.
6. Qualify release packaging, minimum configuration startup, repeat/recovery
   and compatible rollback before declaring production readiness. Follow the
   [commissioning/recovery runbook](factory-site-commissioning-runbook.md)
   and existing maintenance approval requirements.

The conformance test
`tests/deployment/Invoke-ProductionTimingDefaultsConformance.ps1` loads the
actual combined examples with synthetic placeholder values and checks the pure
shipping validators for deployment/start/each component restart. It also checks
unsubstituted examples are rejected and that original processing bindings are
retained. The test performs no SQL queries, service launch or configuration writes.
Passing this test proves the shape is accepted; it does not establish SQL
commissioning, live acquisition, OEE evidence availability or rollout approval.
