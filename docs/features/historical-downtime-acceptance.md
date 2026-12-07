# Historical downtime reporting — local functional acceptance

Use a disposable writable development database with retained activity, configured shifts and reason master. Do not use production or the preserved incident restore. Start the existing development launcher with the normal authenticated supervisor workflow. Record the checked-out commit, database name, selected site, machines, production dates and shift identities.

## Workflow

1. Select a completed shift with published availability and nonzero planned nonrunning time. Record planned and running seconds from the availability loss report.
2. In Supervisor machine activity select an exact durable stopped period within planned time. Submit a configured reason and explanation. Before approval, load historical downtime in Date Range; the corresponding loss must remain unclassified (account for other existing approvals).
3. With a different authorized reviewer approve the explanation. Refresh historical downtime. The approved reason must receive only its exact historical planned loss duration; breaks and time outside the shift must not be attributed. Total loss must not change.
4. Check that classified plus unclassified seconds equals planned minus running seconds. A rejected explanation must not classify loss. Missing historical evidence must be unavailable, not zero.
5. Select machine, production line and factory reporting levels. Compare totals for the same selected machines, using machine-hours, not elapsed factory hours. Check daily versus selected-period totals for complete coverage.
6. Export all downtime rows to CSV and compare raw seconds and coverage with the display. Change dates and machine selection; old results and export must disappear. Check pagination if more than ten groups/days exist.
7. Restart the local services and repeat the report. Record discrepancies, HTTP status and timings; do not change historical observations or checkpoints to make the test pass.

## Acceptance record

Record expected and actual planned seconds, running seconds, classified seconds, unclassified seconds, reason codes, expected/qualified occurrences, report level and CSV comparison. Capture screenshots and response evidence without credentials. Approvals reflect current decisions, while duration evidence is historical. A missing eligible stopped period makes the approval scenario inconclusive.

CI regression coverage is not a substitute for this local SQL-to-browser workflow. No production deployment is authorized by this runbook.
