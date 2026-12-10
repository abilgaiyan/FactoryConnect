# PR 502 — Runtime planning cutover

Verified against EdgeProductionMetricInputServiceCollectionExtensions.cs and MachineShiftRosterMaterializationWorker.cs on the PR branch.

## Existing contracts to preserve

- ShiftScheduleAssignment: original string assignment, company, site, optional line and shift identities; name, timezone, local start/end, start-day offset, active weekdays, effective start and exclusive end.
- PlannedProductionScheduleAssignment: independent string identity, company/site/line, timezone, effective dates, active weekdays, planned windows and break windows with optional start-day offsets. Retained assignment chains require adjacent exclusive boundaries and a common timezone. Do not derive planned windows from shifts or assign breaks to shifts without evidence.
- ProductionContextAssignment: original identity, company/site/line/machine, optional order/operation/part/operator and timestamp boundaries.
- ProductionContextProcessingScope: machine and activity stream, company/site/line and optional production start.
- Quantity stream and processor identity: existing supervisor and non-supervisor processors use different prefixes. Preserve durable checkpoint ownership; changing source requires an explicit transition.

## Implementation sequence

1. Extend SQL master representation to retain the above contracts losslessly, including explicit mapping between organization GUIDs and existing domain string identities. Reject unmapped identities; never generate replacements for commissioned IDs.
2. Reuse existing domain validation, InMemoryShiftScheduleReader and InMemoryPlannedProductionScheduleReader validation for loaded snapshots. Preserve planned-window boundary validation and existing roster materialization behavior.
3. Introduce SQL-backed snapshot loading after schema qualification and before runtime registration/materialization. Both API and Edge must consume the same authority. Initial activation may require controlled restart; no silent JSON fallback.
4. Qualify original and SQL-loaded snapshots on isolated restored evidence, comparing occurrence IDs, UTC bounds, planned intervals, breaks, production context and processor checkpoints. Existing materialized history must not be rewritten.
5. Remove migrated JSON business dependencies only after equivalence. Keep technical batch size, polling and explicit emergency suspension separate.

## Current limitations

The existing PlanningShiftDefinition payload is not a lossless representation of these contracts: GUID-only shift/assignment IDs, missing active weekdays and shift start-day offset, and nested breaks instead of independent planned-production assignments. Resolve these gaps before wiring the saved-site resolver into runtime. Actual Gajra files and API consumers remain to be verified. This document does not authorize production activation.
