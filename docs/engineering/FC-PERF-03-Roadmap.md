# FactoryConnect V1 — FC-PERF-03 restored roadmap

Restored 2026-12-22 from the user-approved December 18 roadmap.
Baseline HEAD: `fb043e7af6855fa314062fc21a883c13aac1d9cd`.
Local changes remain uncommitted. Production deployment is not authorized.

## Controlling roadmap

- FC-PERF-03B — Fast revision-qualified reporting.
- FC-PERF-03C — Targeted correction and revision coherence.
- FC-PERF-03D — Incremental publication optimization.
- FC-PERF-03E — Independent historical verification (current priority).
- FC-PERF-03F — Administrator verification monitor.
- FC-PERF-03G — On-demand historical investigation.
- FC-PERF-04 — Complete performance qualification.

## Baseline and preservation

Reference downtime workload: 85.599 s originally, latest observed 22.697 s;
publication verification 20.104 s; 2,018 SQL commands versus 8,250 originally.
C2A focused tests 13/13 passed. Latest latency is a single measurement, not P95.
Preserve migration 067, narrow-key pagination, exact-shift TVP, historical batching,
combined authoritative retrieval, single archive inventory retrieval and temporary profiling.
Full response equivalence, cancellation, concurrency and full regression remain pending.

## 03E.1 audit

Candidate exact-key/window retrieval, shadow comparison, authoritative reconstruction,
publication checkpoints and processor gates exist. Candidate wiring is selective.
The targeted architecture and persistence exports did not identify dedicated independent
verification persistence, worker or administration API. This is a search finding,
not proof of repository-wide absence. Assessment authority verification is distinct.
Existing migrations 005 and 021 provide publication/containment persistence.
Existing Edge workers provide hosting patterns.

## 03E.2 proposed authority contract

- Bind verification to exact projection processor, aggregation processor, stream,
  source revision, canonical result digest, evaluation policy and verifier contract.
- Distinguish pending, verified and invalid evidence from execution failure or cancellation.
  Supersession is independent of integrity status.
- Success covers only the declared, completely validated scope. Never advance across
  gaps or transfer success to a newer result. Reverification must detect later corruption.
- Persist discrepancies without modifying source evidence. Do not erase a known
  discrepancy on operational failure. Define explicit re-verification resolution semantics.
- Keep authoritative reporting unchanged until replacement authority is qualified.
- Routine reporting ultimately uses bounded publication validation and explicit status;
  invalid evidence must not silently contribute to valid aggregates.
- Bound transaction duration and concurrency; existing shared processor gate and
  Serializable verifier can delay publication. Qualify isolation before scheduling.

## Next slices

03E.2 finalize contract against existing schema and identity types.
03E.3 implement domain contracts/tests, then authorized additive persistence.
03E.4 independent bounded execution; 03E.5 incremental restart-safe progress;
03E.6 scheduling and resource isolation; 03E.7 status-aware reporting;
03E.8 qualification. These subdivisions are provisional.
03F and 03G remain separate roadmap stages.

## Acceptance and constraints

Individual machine P95 <1 s; 100-machine factory OEE P95 <5 s;
reference downtime <5 s. Preserve formulas, acquisition, corrections and exact-cut integrity.
No automatic repair, global cache, timeout increase or verification bypass.
No commit, push, new migration or production deployment without applicable authorization.
Exclude diagnostic artifacts, local settings and backups from commits.
Functionality First: focused changes, regression tests, real-data qualification,
concise evidence-based updates. Suspend further synchronous first-pass optimization.


## 03E.9E — reporting configuration consolidation

The normal SQL Server reporting profile is optimized: published candidate reporting
and status-aware downtime are enabled, with shadow comparison disabled. No
reporting-mode configuration is required for a normal deployment.

For controlled engineering diagnostics, the optional
`PersistenceProviders:SqlServer:ReportingMode` setting (environment variable
`PersistenceProviders__SqlServer__ReportingMode`) accepts one of:

| Mode | Published candidate | Status-aware downtime | Shadow comparison |
| --- | --- | --- | --- |
| Optimized (default) | On | On | Off |
| Strict | Off | Off | Off |
| Shadow | Off | Off | On |

Shadow performs the existing strict-versus-candidate comparison on applicable
operational metric windows; it does not enable optimized downtime or change
the authoritative result. Strict is the engineering comparison/rollback profile.
Neither mode changes historical verification worker or administrator request settings.

Existing deployments and qualification scripts may continue to use the legacy
`ReportingPublishedCandidate`, `ReportingStatusAwareDowntime` and
`ReportingShadowVerification` switches without specifying `ReportingMode`.
Their previous valid combinations and partial overrides are preserved, including
the shadow-only default. These keys are compatibility inputs, not recommended
deployment settings. Remove **all three** legacy keys from all configuration
sources before selecting a named mode. A mix of named and legacy settings,
an unknown or empty mode, or a legacy shadow/optimized conflict fails SQL
configuration resolution rather than silently picking a different mode.
Leave all four settings absent for the standard deployment.

This configuration change does not alter calculation logic, historical
verification authority, evidence contracts, migrations or administrator permissions.
Default-configuration runtime qualification remains a separate acceptance gate.

### 03E.9E.3 — simplify SQL reporting startup

Use the minimal writable development example with explicit database identity,
SQL source discovery and reporting-only startup. The normal application reporting
mode and supervisor feature defaults need no repeated switches. Existing local
settings remain supported; explicit command-line switches override the profile.
Unused Edge-only settings do not block SQL reporting-only startup. Keep live
acquisition disabled and require the existing commissioning/authority checks
when intentionally starting Edge. Reporting-only is not SQL read-only and does
not disable API verification workers. Production deployment contracts are
unchanged; do not duplicate reporting flags in commissioned configuration.

Acceptance: run the isolated writable settings conformance script, then smoke
test the normal optimized reporting configuration on the disposable clone.

### 03E.9E.4 — production timing default consolidation

Remove API/Edge freshness ages and Dashboard request timeout from the new site
templates; the release-owned application settings already specify these values.
Accept omission consistently in deployment, runtime/BootSafe and all component
restart validation paths, while rejecting malformed explicit values and invalid
inherited overrides for omitted timings. Preserve existing commissioned files,
connection strings, device and processor ownership, and deployment safety checks.
The frozen deployment topology remains unchanged. Consolidation of machine
inventory and feature activation requires separate qualification; do not
implicitly change production ownership or write authority.

Acceptance: run the production timing defaults conformance test and existing
deployment lifecycle regression tests. Actual default-configuration runtime
qualification is a separate acceptance gate.


### 03E.9E.5–8 — activation and inventory configuration

Consolidated supervisor activation and accepted explicit SQL-authoritative
API/Edge acquisition inventories and Dashboard source discovery, preserving
legacy lists, authorization, exact reporting identities and restart barriers.
Local acceptance for 03E.9E.8: production configuration conformance, Dashboard
restart D01–D18 and 226 Dashboard tests passed (reported at checkpoint
`cfc53d06`). Live acquisition and complete installed-runtime qualification have
not been established by these tests.

### 03E.9E.9 — minimum deployment configuration contract

Document the classified [production configuration contract](../deployment/minimum-production-configuration.md)
and provide the combined SQL-inventory examples, exercised by the existing
production configuration conformance suite. Keep the static release templates
and legacy compatibility inputs intact. The production processing list,
qualified SQL planning/signal/quantity/context authority, roster dates and
security/transport choices remain explicit commissioning boundaries. No new
runtime keys, schema changes, auto-activation or production deployment.

Next: qualify an isolated restored clone with the combined mode, actual source
and report equivalence, authorization, processing/stream continuity and
restart/recovery. Then qualify packaging and rollback before release/merge;
complete FC-PERF-04 system qualification before production readiness.
