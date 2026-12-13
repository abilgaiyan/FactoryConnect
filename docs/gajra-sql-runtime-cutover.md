# Gajra SQL runtime commissioning — candidate, not deployment authorization

Use only the restored local FactoryConnect_V1_Gajra_Work database. Keep Edge stopped during import and evidence inspection. Verify the actual SQL server and database independently; a database name alone does not establish isolation. Preserve a backup and baseline checkpoint and reporting evidence.

## Prerequisites

- Apply the branch migrations using the existing local migration procedure before starting SQL inventory mode.
- Import the explicitly selected scripts/dev/fixtures/gajra-master-bootstrap.json through the authenticated bootstrap API with SQL runtime switches disabled. Preview first; inspect all receipts and verify exact retry.
- Run scripts/dev/Inspect-GajraSupervisorQuantityCutover.sql and qualify existing accepted publications, receipts, frozen completion evidence and checkpoints. Inspect historical quantity overlap by machine shift before enabling processing. Empty evidence profiles are not approval.
- Resolve the receipt-scope regression tracked in PR #514 before integrated quantity acceptance. Do not assume green CI proves restored data compatibility.

## Candidate configuration (do not apply before acceptance)

Edge settings, merged into the existing local configuration rather than replacing it:

```json
{
  "Edge": {
    "SqlAcquisitionInventoryEnabled": true,
    "OrganizationSiteId": "5a659ad2-df76-44a1-90a6-b1da6381fb7d",
    "SqlPlanningEnabled": true,
    "SqlPlanningBusinessDate": "2026-12-13",
    "SqlSignalMastersEnabled": true,
    "SqlQuantityMastersEnabled": true,
    "SqlProductionContextsEnabled": true,
    "AcquisitionOnly": false
  },
  "MTConnect": {
    "PollingInterval": "00:00:01",
    "AcquisitionEnabled": false
  },
  "DemoCanonicalInputs": { "Enabled": false }
}
```

The business date is an example explicit rehearsal date, not a rolling selection policy. SQL quantity masters select Supervisor processing directly; enabling them is not a harmless preview. AcquisitionEnabled=false does not disable downstream processing. Keep Edge stopped until evidence acceptance. Preserve existing technical settings and local connection strings.

API settings: Api:SqlAcquisitionInventoryEnabled=true, Api:OrganizationSiteId equal to the site above, MTConnect:PollingInterval=00:00:01. SQL inventory loads before the startup gate, so migrations and masters must already exist. Dashboard retains configured operational reporting sources and obtains presentation grouping from the authorized API scope when machine access enforcement is enabled.

## Acceptance

Compare existing machine IDs, legacy operational scopes, shift rosters, acquisition and processing checkpoints, and historical OEE before and after the controlled local rehearsal. Both machines share administrative Line - 1; legacy operational line IDs remain distinct. Verify no duplicate quantity contribution, no replay of already represented production, no missing or conflicting source receipt, and no synthetic quantity. Qualify new Supervisor shift completion through the standard metric pipeline and reporting. Stop on any mismatch; preserve evidence and do not reset checkpoints or delete historical facts.

No production activation is authorized by this document.
