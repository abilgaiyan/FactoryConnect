# Local master bootstrap rehearsal

Use scripts/dev/Import-FactoryConnectMasterBundle.ps1 with an authenticated administrator WebRequestSession against a loopback API connected to an isolated restored database. Verify the database connection independently before applying: loopback does not prove database isolation.

The reviewed JSON bundle has version: 1, organization (OrganizationBootstrapInput), machines (MachineBootstrapDocument), and planning (array of PlanningRequest objects: siteId, effectiveFrom, shifts, snapshot). Preserve original domain identifiers and SQL GUIDs. Do not include credentials.

Default execution previews machine content only. -Apply additionally requires ShouldProcess confirmation unless explicitly suppressed. Organization and planning conflicts are checked during import, not preview. Requests stop on error; earlier successful requests may remain committed. Repeat only the identical reviewed bundle after resolving conflicts. The utility does not activate machines or remove configuration files.

Actual Gajra extraction/mapping, script execution testing, SQL conflict preflight and runtime acceptance remain pending.
