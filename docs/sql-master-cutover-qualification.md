# SQL master cutover qualification

PR 502 is not deployment authorization. Use an isolated restored database and keep original configuration files.

## Required input inventory

Record the original company/site/line domain identifiers and corresponding SQL organization GUIDs, machine GUIDs, MTConnect device and stream keys, signal mappings, quantity source, counter binding, shift and planned assignment IDs, effective dates, weekdays, timezone, break offsets and production context assignments. Do not generate replacement machine or assignment identities. Do not include passwords or connection strings in the import evidence.

## Commissioning order

1. Organization hierarchy and existing administrator.
2. Acquisition master and signal mappings.
3. Quantity master and CNC binding where applicable.
4. Planning snapshot with explicit organization-to-domain mapping.
5. Production context master with original effective intervals.
6. Activate only qualified machines.

Each initial import must be repeatable. Conflicting existing data must stop commissioning. Per-master transactions are not a site-wide atomic import; retain a receipt for each completed step and do not enable SQL runtime authority until all required masters are qualified.

## Acceptance before removing business JSON

Compare original and SQL-derived machine/stream/processor identities, retained checkpoints, shift occurrences, planned intervals, production contexts, supervisor evidence and OEE results. Restart API and Edge against the isolated database with business JSON removed. Check missing-master rejection and no fallback. Retain before/after evidence and verify historical reports are unchanged. The explicit planning business date and transitional authority switches are not yet final cutover semantics.

## Gajra

Actual deployed configuration has not been qualified. No hardcoded customer seed or production import is authorized. A reviewed mapping and executable import workflow remain required.
