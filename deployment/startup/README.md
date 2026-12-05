# Reusable Windows startup supervisor (development candidate)

This feature is installation-neutral: no customer, site or machine names are embedded in scripts. All acquisition sources require explicit authorization in a local configuration.

## Contents
- `Watch-FactoryConnectStartup.ps1`: repeated supervision, or `-Once` for a single active recovery cycle; `-CheckOnly` for a read-only, single-cycle diagnostic (no process launches or log writes).
- `Install-FactoryConnectStartup.ps1`: preview by default; `-Install` registers an elevated SYSTEM task at boot.
- `startup.config.example.json`: disabled example, not production-ready.

## Usage
Copy the example configuration to a site-local JSON file; verify executable paths, command lines, health endpoints and commissioning permissions. In elevated PowerShell:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install-FactoryConnectStartup.ps1 -ConfigPath .\startup.config.json
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Watch-FactoryConnectStartup.ps1 -ConfigPath .\startup.config.json -CheckOnly
# One active recovery cycle (may launch processes):
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Watch-FactoryConnectStartup.ps1 -ConfigPath .\startup.config.json -Once
# Only after reviewing scripts and local configuration:
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install-FactoryConnectStartup.ps1 -ConfigPath .\startup.config.json -Install
```

The installer does not start the task or change existing tasks. Installation refuses recognized existing FactoryConnect startup tasks; verify any differently named custom tasks manually before installing. Test as SYSTEM on a development machine and validate data freshness, restart, rollback, and permissions before production deployment.

## Known limitations
This is a process-presence and HTTP-level supervisor, not a full ingestion-freshness monitor. A partially running application is left untouched for investigation. Runtime launcher is invoked only when all three app processes are absent. Task Scheduler retries a failed supervisor, but cannot by itself prove recovery of every acquisition process. Do not replace a running site-specific supervisor before a planned maintenance window.

## Optional Dashboard-only recovery

Set `enableDashboardRecovery` to true only after commissioning `dashboardRecoveryMachineId` and `dashboardRecoveryProcessorId` to an exact configured Dashboard source. The watcher invokes the selected release's `Restart-FactoryConnectDashboard.ps1 -RecoverAbsentDashboard` only when Edge and API are present and Dashboard is absent. The recovery authority validates ownership, configuration, maintenance barriers and health. CheckOnly never launches recovery. three persistent attempts per component are allowed; restarting the watcher resets this budget. Existing site watchers are not overwritten. Validate under SYSTEM before enabling on site.

## Optional API-only recovery

Set `enableApiRecovery` to true after site acceptance. Only an absent API with Edge and Dashboard present is eligible. The selected release recovery script verifies ownership, maintenance barriers and health. CheckOnly never launches recovery. three persistent attempts per component; restarting the watcher does not reset the budget. Existing site watchers are not overwritten.

## Persistent recovery budget

Automatic component recovery reserves one of three attempts in `deployment/startup-recovery-budget.json` before launch, under an exclusive budget lock. Successful recovery does not reset the counter. Invalid or inaccessible state blocks recovery. After investigation, stop the watcher and archive the budget file before explicitly resetting all counters; do not remove it during normal operation. A missing file initializes a new budget. BootSafe startup is not covered by this component budget.
