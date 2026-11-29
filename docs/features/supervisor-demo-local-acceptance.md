# Supervisor-approved OEE local acceptance

Local development only. Do not enable on production without separate approval.

1. Update the local V1 checkout to main and use the existing local commissioning startup configuration. Set `SupervisorDemo__EnableReads=true` in the API process environment before starting it. Retain the configured commissioning read-only SQL connection and authenticated operational access.
2. Select a closed shift with calculated Availability and a reporting source revision in Supervisor workspace.
3. Record exactly one production entry with order, part, operation, good and rejected quantities; approve its current revision using the local review workflow. Ensure an effective accepted cycle override or captured cycle default exists for that context.
4. Select Calculate demo OEE. Compare Availability to APT/POT, Performance to total quantity times ideal cycle seconds divided by APT, Quality to good/total, and OEE to their product. Compare against actual SQL-backed evidence, not illustrative values.
5. Verify missing cycle, zero production, unapproved current revision, multiple entries and conflicting time evidence do not fabricate OEE. Verify a different shift does not reuse previous evidence.
6. Record machine, exact shift bounds, reporting revision, quantities, cycle source and displayed ratios. Disable the demo flag after testing.

The demo is a read-only preview, not independently verified canonical OEE publication. The existing approval and publication path remains unchanged. Local acceptance is not yet recorded.
