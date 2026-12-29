# Local development: restored SQL reporting database

Use this launcher to run the **API, Dashboard gateway, and built React UI** by default against a **physically READ_ONLY** restored SQL Server database. It does not start Edge, MTConnect polling, migrations, fixtures or Vite. It does not modify tracked appsettings files.

From the repository root, use the defaults (SQL instance `DESKTOP-1PJK2OB\FCINVENTORY` and database `FactoryConnect_Gajra_Investigation_20261102`):

```powershell
.\scripts\dev\Start-FactoryConnectLocal.ps1
```

Override the target only when needed:

```powershell
.\scripts\dev\Start-FactoryConnectLocal.ps1 -SqlInstance 'DESKTOP-1PJK2OB\FCINVENTORY' -Database 'FactoryConnect_Gajra_Investigation_20261102'
```

By default, the launcher builds the Dashboard project, which runs `npm ci` and `npm run build` through the existing MSBuild target, then serves the resulting React UI at `http://127.0.0.1:5090/`. The API binds to 127.0.0.1:5080. Use `-ApiOnly` to skip Dashboard and frontend builds. The `-Dashboard` switch remains accepted for compatibility, but is no longer required. Dashboard sources are not automatically populated from SQL: if the UI shows no machines, configure the existing Dashboard source definitions separately.

**Requirements:** Windows PowerShell 5.1 or PowerShell 7+, .NET 10 SDK, Node.js 24.14.1 and npm for Dashboard builds, a restored compatible database in SQL Server READ_ONLY mode, and Windows integrated SQL authentication. For another SQL identity, set a connection string in your shell's environment and pass `-ConnectionStringEnvironmentVariable 'MY_LOCAL_SQL_CONNECTION'`; never paste credentials into the script invocation.

The launcher checks the database identity and READ_ONLY mode, builds the selected project(s), starts only the selected local processes, and waits for basic health. `/health` is a startup signal, **not** proof that report evidence is complete. Ctrl+C ends the session. If the API fails at schema compatibility or the SQL shared migration lock, review console diagnostics; do not bypass the check or write to the database.

**Existing process on port 5080?** Stop it deliberately in its own console first. This launcher refuses to reuse or kill unrelated processes.

Report the canonical query directly against `http://127.0.0.1:5080/api/reporting/v1/operational-metrics/production-day-shifts/query`. A 30-second Dashboard timeout is a separate known P0 performance issue, not a startup failure.

This convenience script is **not** a general permission-isolation solution. READ_ONLY is enforced at the database level, but the authenticated SQL identity may be privileged. Use only local investigation restores; never aim it at live production.

## Local current-state machine inventory

The launcher supplies two API-side MTConnect inventory entries, GG-003 (`677b030b-1ede-4a67-82ae-6a494791357f`) and MOXA-001 (`bfa0dc97-9a68-45ed-b189-1dacb7d863f0`). This is **owner registration only**; neither Edge nor an MTConnect poller is started. BaseUri is a syntactically valid local placeholder, not a proxy connection.

The GG-003 device key defaults to `DEWAS-SR-GG-003` (known activity stream `mtconnect:DEWAS-SR-GG-003`). MOXA-001 defaults to `MOXA-001` as a convenience placeholder **not verified against the restored database's authoritative stream key**. Override the keys if the database uses different device identities:

```powershell
.\scripts\dev\Start-FactoryConnectLocal.ps1 -Gg003DeviceKey 'DEWAS-SR-GG-003' -MoxaDeviceKey '<actual-moxa-device-key>'
```

After startup, query `/api/machines/v1/{machineId}/current-state` for each machine. A `503` can still indicate an unavailable stable authority cut or a policy mismatch. A `200` with stale/no evidence is not a live machine state. The launcher does not synthesize current-state evidence or change the SQL database.

## Development-only Supervisor Desk UI

To launch the API, Dashboard gateway, and Vite development UI together against the restored database:

```powershell
.\scripts\dev\Start-FactoryConnectLocal.ps1 -Database 'FactoryConnect_Gajra_Demo_20261030' -DevUi
```

Open `http://127.0.0.1:5173/supervisor-preview`. The `-DevUi` switch starts a separate Vite process on loopback and proxies `/api`, `/dashboard`, and `/health` to the selected local Dashboard gateway. Use `-UiPort` to override Vite's port. `-ApiOnly` and `-DevUi` cannot be combined. The production-mode React bundle served on port 5090 still excludes the sample supervisor preview. Vite's sample workflows are not authenticated or durable and must not be used for factory operations. Ctrl+C stops the processes owned by the launcher.

## Writable development: commissioned SQL reporting

For a disposable, writable restored clone, copy
`scripts/dev/development.settings.example.json` to
`scripts/dev/development.settings.json` **only if the local file does not already
exist**. Set the SQL instance and database to the intended clone. The example
uses SQL-discovered machine inventory and reporting sources, with Edge stopped
and the built Dashboard UI enabled. Default ports are 5080 and 5090; Vite is
optional. No reporting-mode or supervisor-feature switches are needed for the
normal configuration.

```powershell
.\scripts\dev\Start-FactoryConnectWritableDev.ps1
```

SQL mode still requires a commissioned site; the launcher resolves a unique
commissioned site or accepts `OrganizationSiteId` when necessary. Existing
local settings and explicit switch overrides remain supported. For an existing
SQL-mode configuration, use `-ReportingOnly` or set the JSON boolean
`ReportingOnly` to true to keep Edge stopped. To intentionally start retained
evidence processing after verifying the commissioning and non-overlap
prerequisites, use:

```powershell
.\scripts\dev\Start-FactoryConnectWritableDev.ps1 -ReportingOnly:$false
```

This assumes `SqlOeeProcessing` is true in the local settings. If SQL mode is
not configured, specify `-SqlOeeProcessing` explicitly. SQL processing still
rejects a legacy processing-settings path when starting Edge. For initial
commissioning without the SQL inventory, use:

```powershell
.\scripts\dev\Start-FactoryConnectWritableDev.ps1 -ApiOnly -SqlOeeProcessing:$false -ReportingOnly
```

Clear a conflicting explicit Dashboard or DevUi selection first.
Do not delete existing legacy files merely to run a report.

**ReportingOnly is not a read-only database security boundary.** This writable
launcher may still apply migrations (default) and exposes configured
authenticated write features. Historical verification workers are controlled
separately; reporting-only stops Edge, not API-hosted verification. Use the
physically READ_ONLY launcher above for investigations requiring immutable SQL.

For normal production deployment, optimized reporting is now the application
default. Do not add `ReportingMode` or legacy reporting switches to a new
commissioned configuration. For existing installations, review and remove
legacy overrides deliberately as described in the performance roadmap; do not
overwrite site-specific files, protected connection strings or commissioning
identities. The existing deployment and migration safety checks remain in force.
