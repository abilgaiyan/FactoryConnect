# Existing configuration inventory

Export-FactoryConnectMasterInventory.ps1 reads one explicitly selected Edge JSON file, hashes it and exports allowlisted acquisition identities, shift schedule fields and production machine identities. It refuses overwrite and credential-bearing endpoint URIs. It does not contact SQL or machines.

This is deliberately an incomplete review inventory, not a migration bundle. Configuration overlays and environment overrides are not resolved. Signal mappings, quantity source, production contexts, planned windows and breaks, and SQL organization GUID mapping require additional extraction and review. Do not infer missing IDs or schedules. Treat the output as internal factory information.

Example (adjust the source path to the actual captured configuration):
```powershell
.\scripts\dev\Export-FactoryConnectMasterInventory.ps1 -EdgeConfigurationPath 'F:\Development\FactoryConnect\factory-backups\config\edge.production.json' -OutputPath '.\gajra-master-inventory.json'
```
Run from the PR branch checkout. This is read-only with respect to the source and database. PowerShell execution acceptance remains pending.
