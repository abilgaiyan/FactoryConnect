# Factory Site Commissioning and Recovery Runbook

## Purpose and scope

Reusable operator guidance for a Windows factory server running FANUC adapter, MTConnect Agent, FactoryConnect Edge, API, Dashboard, and SQL Server. Replace placeholders with approved site values before use. This document contains no customer-specific commissioning identifiers.

Follow the governing [factory demo deployment contract](../features/FC-032.4-factory-demo-deployment-contract.md), [Dashboard LAN deployment guide](factoryconnect-dashboard-lan.md), and the deployment scripts supplied in the exact release. This runbook does not authorize an unscheduled restart, SQL repair, reboot, or service/task installation.

## Before deployment

1. Verify the exact target host, machine identity, CNC/MTConnect endpoints, SQL instance/database, and network bindings from the approved site manifest. Do not confuse servers belonging to different plants.
2. Preserve permanent machine identity, existing production configuration under the install root's `config` directory, SQL history, and deployment evidence. Never regenerate a commissioned MachineId to fix a mapping problem.
3. Validate release ZIP byte length and SHA-256 on source and destination. A source commit alone does not imply identical ZIP bytes. The official deployer must independently validate its internal manifest.
4. The packaged release may have one top-level directory containing `release.json` and `MANIFEST.sha256`. Do not require `release.json` at the ZIP root or transfer a separate manifest unless the exact release contract requires it.
5. Distinguish repository paths such as `scripts/deployment/Deploy-FactoryConnect.ps1` from the deployed script at `<InstallRoot>\current\Deploy-FactoryConnect.ps1`. Confirm paths in the selected release.
6. If Windows PowerShell blocks a reviewed deployment script, inspect `Get-ExecutionPolicy -List`. A process-only exception (`Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force`) may be used **only if permitted by site security policy**; do not change machine-wide policy as a shortcut.

## Safe deployment boundary

The official deployment operation can validate artifacts, stop verified-owned application processes, run schema migrations, switch the selected release, and start Edge/API/Dashboard. It is **not** a nondisruptive file copy. Schedule an approved maintenance window, verify SQL readiness, and preserve acquisition continuity where possible. On a partial or failed deployment, retain logs and state; do not delete ownership/intent files, kill unidentified processes, or repeatedly rerun without diagnosis.

A `BootSafe` runtime startup mode is distinct from a normal deployment/reconciliation operation. Never assume it will repair arbitrary partial states. Automatic Windows startup and acquisition bootstrap require their own separately tested and authorized commissioning.

## Incident lessons and diagnosis

| Symptom | Lesson / verification |
| --- | --- |
| Edge exited after SQL connection errors | Capture exact Edge and SQL Server logs. SQL error 18461 can indicate rejection under single-user mode, but the originating event and process-shutdown cause must be investigated rather than assumed. |
| Persisted runtime state says `Owned` or `runtimeRunning` while Edge is missing | Treat runtime metadata as historical ownership evidence; independently inspect live processes, executable paths, PIDs and current logs. |
| API health fails on loopback | Inspect the configured bind address and actual listener. A healthy API bound to a specific LAN IP may not answer `127.0.0.1`. |
| Dashboard serves HTTP 200 but operational metrics are missing | Verify effective `Dashboard.Sources[n].MachineId` and `ProcessorId`, not only process health. The operational metrics identity follows `operational-metrics:<MachineId>:builtins-v1`; it is not the machine-state activity processor ID. Confirm the report's exact scope and evidence. |
| SQL service is running but Edge cannot persist | Check database state, authentication context, permissions, schema readiness, connectivity and application errors separately. An operator's successful SQL login does not prove a service identity can connect. |
| Processes and HTTP health are green but production data is absent | Query raw observations twice at a meaningful interval; verify new persisted records and fresh source timestamps. Do not infer good-part counts or OEE from raw counter changes. |
| App stops after logoff/reboot | A console-launched executable is not a supervised Windows Service. Design and validate acquisition bootstrap, runtime process ownership, SYSTEM SQL permissions, and reboot-safe startup before enabling a scheduled task. |

## Read-only health checklist

Run in Windows PowerShell on the **approved target server**. Supply actual site configuration values; the examples below deliberately do not contain real customer hostnames, machine IDs, or addresses.

~~~powershell
# Confirm host identity before continuing.
$expectedHost = '<approved-server-name>'
if ($env:COMPUTERNAME -ne $expectedHost) { throw 'Wrong target server' }

Get-CimInstance Win32_Process |
  Where-Object { $_.Name -in @('fanuc.exe','agent.exe','FactoryConnect.Edge.exe','FactoryConnect.Api.exe','FactoryConnect.Dashboard.exe') } |
  Select-Object Name,ProcessId,ExecutablePath

# Set the exact approved SQL service name.
Get-Service -Name '<sql-service-name>'

# Confirm actual bind addresses and owning processes.
Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
  Where-Object { $_.LocalPort -in @(7888,5001,5080,3000) } |
  Select-Object LocalAddress,LocalPort,OwningProcess

# Test URLs from the approved site manifest, not assumed loopback endpoints.
$healthUrls = @('<mtconnect-probe-url>','<api-health-url>','<dashboard-live-url>','<dashboard-ready-url>')
foreach ($url in $healthUrls) {
  try { "$url : $((Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 5).StatusCode)" }
  catch { "$url : FAIL $($_.Exception.Message)" }
}
~~~

Read-only SQL observation sample (replace placeholders with exact commissioned values):

~~~sql
SELECT COUNT_BIG(*) AS TotalObservations,
       MAX(ObservedAt) AS LatestObservedAt,
       MAX(Position) AS HighestPosition
FROM dbo.MachineObservation
WHERE MachineId = '<approved-machine-guid>';
~~~

Take two samples while new observations are expected. Compare timestamps and count/position. A stationary value alone does not prove a fault if the source was inactive or disconnected; correlate with agent and Edge logs.

## Acceptance after recovery

- Correct selected release and deployment status, corroborated by **live** Edge/API/Dashboard processes.
- MTConnect adapter and Agent have expected listeners and valid probe data.
- API and Dashboard respond at their **configured** addresses; dashboard report resolves its exact operational-metrics processor identity.
- SQL application database is available to the actual runtime identity and raw observations are durably advancing.
- Unavailable Performance, Quality, or OEE inputs remain explicitly unavailable; no fabricated zero, good quantity or ideal cycle time.
- Preserve incident logs and document the confirmed cause separately from hypotheses.
- No unattended restart or reboot-safety claim until a separately approved end-to-end reboot and recovery test passes.

## Minimum production report configuration

For the complete, current classification of required settings, optional
defaults, commissioned SQL authorities and privileged activation, see the
[minimum production configuration contract](minimum-production-configuration.md).
It includes repository examples of the combined SQL-inventory profile. The
legacy release templates and commissioning/ownership workflow remain unchanged.


New production configuration templates no longer require three application timing
defaults to be repeated in the site files:

| Site file | Optional setting | Release default |
| --- | --- | --- |
| api.production.json | CurrentState.Freshness.MaximumCurrentAge | 30 seconds |
| edge.production.json | CurrentState.Freshness.MaximumCurrentAge | 10 seconds |
| dashboard.production.json | Dashboard.RequestTimeout | 30 seconds |

The packaged application settings own these defaults. Explicit positive site
values remain supported, including previously tuned installations. If omitted,
a valid inherited process-environment override can still take precedence; check
the actual service/startup identity's environment when qualifying defaults.
The deployment, runtime/BootSafe and component restart validators accept omitted
timings but reject invalid explicit values or invalid inherited timings when
the corresponding site setting is absent. Application option validation still
applies (including the Dashboard timeout maximum).

Normal reporting uses the optimized reporting mode with no reporting-mode
setting in the production templates. Retain intentional diagnostic overrides
until reviewed; conflicting mode settings must not be silently removed.
Do not replace existing commissioned files with templates or remove site
identities, connection strings, device bindings, schedules or authorization
configuration. Existing installations need not change their timing settings.
This change does not consolidate the independent SQL/runtime identities or
switch the production deployment contract to SQL-discovered inventory.

## Standard supervisor activation profile

Use the configuration generator from the **same release** as the API and Dashboard
being activated. The standard profile now needs only the following supervisor
settings (in addition to the existing explicit commissioning reader settings):

API production configuration:

```json
{
  "SupervisorLocal": {
    "EnableWrites": true,
    "WriteConnectionString": "<explicit supervisor SQL writer connection>"
  }
}
```

Dashboard production configuration:

```json
{
  "SupervisorLocal": {
    "EnableGateway": true
  }
}
```

These are configuration excerpts, not replacement files. Do not commit credentials.
The explicit candidate generator writes these shared settings instead of eight
repeated API writer pairs and four Dashboard flags. It preserves unrelated settings;
backup, validation and explicit activation are still required. Existing configurations
remain valid and do not have to be changed. Generate consolidated candidates only
after upgrading both applications; a rollback to an older release must also restore
its compatible configuration.

The API profile covers entry, shift targets, shift ideal cycles, cycle review,
review, revision, downtime and downtime reasons. A legacy feature section containing
either writer setting overrides the shared pair as a unit; absent or blank legacy
credentials never fall back to the shared writer. Dashboard feature flags override
the shared gateway flag individually. Missing profiles do not activate anything.
The candidate generator explicitly normalizes these legacy settings to the standard
profile; it is not a passive migration of custom per-feature policies.

Commissioning, authenticated role and machine permissions, SQL permissions, loopback
and explicit LAN transport requirements are unchanged. Part/operation masters,
authoritative production, publication, qualification, CNC diagnostics and independent
verification retain their separate controls. Development can continue using
individual feature switches for isolated qualification.

## SQL-authoritative API machine inventory

For a site whose acquisition masters have already been commissioned and qualified
in SQL Server, the API production configuration can omit its duplicate static
`MTConnect.Machines` list. The existing runtime SQL inventory mode is now accepted
by deployment, runtime startup, Edge restart preflight and API restart validation.

API configuration excerpt (merge into the existing file):

```json
{
  "Api": {
    "SqlAcquisitionInventoryEnabled": true,
    "OrganizationSiteId": "<commissioned organization site GUID>"
  },
  "MTConnect": {
    "PollingInterval": "00:00:01"
  }
}
```

Replace the site placeholder with the actual commissioned site GUID and retain
the existing SQL persistence provider, protected SQL connection string, URL,
authorization and other unrelated API settings. The interval must be positive.
SQL mode uses the commissioned active machine masters, including device keys
and acquisition identities; it does not import, overwrite or reset them.
An absent or false mode still requires the existing static list. A redundant
static list is permitted in SQL mode but is not the inventory authority.
A site with no active commissioned machines or incomplete commissioning receipts
fails startup rather than silently falling back to static inventory.

Do not use inherited environment variables alone to activate this deployment
mode. The installed JSON must select it explicitly. Remove conflicting inherited
colon-form configuration aliases for these SQL inventory settings before
deployment or restart. Normal file-backed configuration continues to be
exported by the release scripts.

This is an opt-in simplification of API inventory, not automatic conversion of
existing installations. The standard templates remain compatible with legacy
sites. Before activation, back up the existing API configuration, confirm that
the commissioned SQL site contains exactly the intended machine identities and
device bindings, and qualify authenticated reporting and access scope on an
isolated restored database. Compare the existing and SQL-resolved inventory and
report results; then restart only under the normal deployment/ownership workflow.
Rollback requires restoring the previous compatible configuration and release
as appropriate. No SQL schema change or acquisition reset is required by this
configuration change.

The remaining configuration boundaries are intentional:

| Settings | Ownership |
| --- | --- |
| SQL persistence and explicitly activated privileged writer connections | Site-specific, protected |
| API and Dashboard addresses, commissioned organization site identity | Site-specific |
| Edge machine bindings, production processing and scheduling | Existing acquisition/processing contract; retain |
| Dashboard reporting sources and expected machine/processor identities | Existing reporting/restart contract; retain |
| Supervisor, commissioning, authorization and LAN activation | Explicit security/operational choices |
| Standard reporting modes, freshness and request timing | Release defaults unless intentionally overridden |
| Diagnostics and qualification overrides | Development or controlled troubleshooting |

Do not remove the Edge inventory or Dashboard source list as part of this
change, or use it to broaden machine authorization. Neither contract is migrated
by enabling SQL inventory for the API.

## SQL-authoritative Edge acquisition inventory

Once the entire intended acquisition site has been commissioned and the SQL
inventory is qualified, the Edge production configuration may also omit its
duplicate `MTConnect.Machines` list. Deployment, runtime startup and Edge
restart preflight accept the existing explicit SQL acquisition mode.

Edge configuration excerpt (merge into the existing file):

```json
{
  "Edge": {
    "SqlAcquisitionInventoryEnabled": true,
    "OrganizationSiteId": "<commissioned organization site GUID>"
  },
  "MTConnect": {
    "PollingInterval": "00:00:01"
  }
}
```

Retain the SQL persistence provider and protected connection string. The site
must be a non-empty organization GUID. The positive polling interval is shared
by the SQL-resolved machines; qualify its equivalence to existing per-machine
intervals before converting a site. The explicit JSON boolean enables this
mode; absence or false retains the static inventory requirement and its
existing validation. A retained static list is ignored by the SQL acquisition
loader. As for API SQL mode, remove inherited colon-form aliases for SQL
inventory settings before launch. API and Edge select their inventory modes
independently.

The SQL loader resolves **all active commissioned machines at the selected site**,
not a subset from the former file. Before activation, compare the exact intended
machine set, endpoint/device bindings, initial sequence and activity stream
identities with the SQL masters. Do not activate if the sets differ or if a
commissioning receipt is missing. The existing loader fails when no active
commissioned inventory exists; it does not fall back to JSON. Existing durable
checkpoints remain authoritative for acquisition resume; this configuration
change neither imports masters nor changes checkpoint data.

Retain `ProductionProcessing.Machines`, schedules, mappings, quantity and
context configuration (or independently qualified SQL authorities), and the
Dashboard source list. This step does not consolidate those settings or change
the independent acquisition-only recovery mode. Legacy templates remain
supported. A captured commissioning file may no longer list acquisition
machine IDs; it is not an effective-runtime inventory or proof of acquisition.

On an isolated equivalent restored database, qualify the matching inventory,
existing production-processing scope and exact stream bindings. Disconnect or
substitute live CNC endpoints only through the existing approved test
commissioning workflow; never point an unqualified restored clone at production
CNC endpoints. Verify startup and restart resume against the same stream
checkpoints, including acquisition from the expected next sequence and no
duplicate or missing observations. Validate reporting and role scope as before.
Keep a protected backup of the old configuration, use the normal deployment
ownership workflow and restore the compatible release/configuration pair if
rollback is required. Do not clear, rewind or rebuild acquisition checkpoints to
make a configuration change succeed.


### SQL-authoritative Dashboard reporting sources

After qualifying API SQL acquisition inventory and organization authorization,
a Dashboard can use authenticated SQL reporting-source discovery rather than
copying machine, processor, site and line IDs into a second inventory.
The installed API JSON must explicitly enable
`Api.SqlAcquisitionInventoryEnabled` and `Administration.EnforceMachineAccess`.
Keep the commissioned API site, SQL connection and polling configuration.

In the existing Dashboard JSON, retain its trusted API base address and set:

```json
{
  "Dashboard": {
    "SqlReportingSourcesEnabled": true
  }
}
```

Merge this setting into the existing object; do not replace the complete
configuration with the example. If no machine profiles are configured,
`Dashboard.Sources` may be omitted. Existing machine profiles still require
static source bindings; retain those bindings until profile discovery is
independently qualified. Static configurations without this explicit JSON
boolean remain supported and must retain their source list. Remove inherited
colon-form aliases for these source settings and API machine access enforcement.

Discovery is per authenticated user's authorized machine scope; it is not
a substitute for commissioning or role configuration. Qualify the actual
authorized machine set and exact published processor identities using
`/dashboard/config` after sign-in. Empty or inaccessible scope must not be
treated as proof of a correctly commissioned site. No database migrations,
machine permissions or metric processing settings are changed by this step.

For an isolated Dashboard restart (including absent-process recovery), the
existing explicit expected machine GUID and exact processor ID are still
required. In SQL mode, also supply an ephemeral authorized session as
`-SqlSourceSession`, obtained using `Read-Host -AsSecureString` (paste only
the value of `fc1.session`, not the cookie name). Do not put the session in JSON,
command history, environment variables, logs or evidence bundles. Use a
trusted local/HTTPS origin; do not send authentication over an untrusted
unencrypted network. The session is sent only to the installed API and
Dashboard origins, with redirect and proxy forwarding disabled.
`ReportingApiBaseAddress` must match the installed API origin for this
operation. The existing API must be running and the account must be permitted
to see the expected machine. The restart checks the exact SQL source identity
before stopping the old Dashboard, then checks the replacement's authenticated
configuration before ownership and final success are published. A missing
session, inaccessible scope, wrong identity or failed check blocks success;
existing ownership/reconciliation rules still apply. A caller with static
sources and SQL mode off does not need a session.

On the disposable restored clone, compare the authorized reporting sources
and report outcomes before and after enabling SQL discovery. Verify static
mode, the SQL-only configuration, correct-role access and denied access,
and isolated restart/recovery without changing API or Edge ownership. Observe
the existing migration, processing and verification-worker safeguards.
