# FC-PERF-01: fixed-state local reporting qualification

The December 16 handover reported Factory OEE for two machines and one day at
154 seconds and 425 full-history reads, plus downtime timeouts. PRs #530–532
batch exact, revision-consistent evidence; #540 adds an opt-in completion-qualified
period report. No real-data latency improvement is established by those merges.

This diagnostic runner performs serial HTTP queries using Python 3.10+ standard
library only. It makes no SQL connection, starts no services, performs no
migration and never changes reporting timeout configuration. It has no production
mode. It accepts only a literal loopback HTTP origin and explicitly allowlisted
reporting POST queries; redirects are not followed. The operator must independently
verify that the local API/gateway is connected to a disposable restored developer
database. A loopback address and a database label do NOT prove the actual backend
target. Do not run against a gateway forwarding to Gajra or any production database.

## Fixed-state preflight

1. On the developer machine, verify the running executable commit, SQL instance
   and catalog, database restore identity, migration ledger, machine/processor
   bindings, and effective configuration. Use separate equivalent disposable
   clones for baseline/candidate. No production SQL or service changes.
2. Keep acquisition and processing stopped for this exact-response comparison.
   Start only the local reporting API (or Dashboard forwarding to that API).
   Capture server logs with reporting timing enabled and Information level for
   FactoryConnect.Reporting.Timing. See gg003-multi-shift-reporting.md for
   environment and stable-cut validation details.
3. Recover the original two-machine, one-day Factory OEE request body from
   local browser Network or saved captures. Use actual commissioned machine,
   processor, site and business-date identities. Save ONLY the JSON request
   body; never save cookies or Authorization headers. Use the same bytes for
   both runs. The factory-oee scenario uses the existing
   /api/reporting/v1/operational-metrics/factories/query route; verify the
   original capture used that exact route. If it did not, do not claim an
   identical reproduction. The factory-downtime scenario uses
   historical-factories-downtime/query; recover its own request and output.
   The three individual-machine scenarios use shifts/query, production-days/query
   and historical-machines-downtime/query respectively. Preserve selection,
   filtering, pagination and revision identities.
4. Use a private evidence folder outside the checkout. Reports may contain
   confidential factory information. Set appropriate filesystem permissions.
   If local authentication is required, use the existing authorized local
   developer session cookie value (fc1.session) in the process environment
   variable FC_REPORT_BENCH_SESSION. Do not put it on the command line, in
   request JSON, or share it. Close/unset it after the local runs.

## FC-PERF-03E.8C.1 reporting scenarios

Use the exact JSON POST body captured for each matching route. All routes below
are relative to /api/reporting/v1/operational-metrics/. These contracts were
inspected at application commit 8dee05d0. The runner does not generate, validate
domain-specific fields, replay continuation tokens automatically, or combine
pages; a sample measures only the captured request. Preserve the exact
selection, context, filters, page size and continuation token where applicable.

| Scenario | Route | Request scope | P95 target (ms) |
| --- | --- | --- | ---: |
| machine-day | production-days/query | Sources (machine/processor), date range, order, filters and page | < 1000 (existing) |
| production-day-shifts | production-day-shifts/query | Exact machine/processor/site/business-date sources, filters and page | < 2000 |
| historical-machines | historical-machines/query | Exact sources, up to 100 machines and 31 business dates (3100 sources) | < 5000 |
| completion-qualified-machines | completion-qualified-machines/query | Exact sources, one business date, up to 100 sources | < 5000 |
| factory-oee | factories/query | Exact sources, one business date, up to 100 sources | < 5000 (existing) |
| production-line-oee | production-lines/query | Exact sources, one business date, up to 100 sources | < 5000 |

New targets are provisional engineering thresholds; existing scenario targets
and strict less-than acceptance semantics are unchanged. The two paginated
routes return a page object; the other four return arrays. Do not substitute
requests from the shift-only or historical-production routes for these routes.
For fixed-state qualification, ensure the verification worker is not changing
the results and keep all response fields, including historical verification
status where present, in strict semantic comparison. A stable fingerprint is
not proof that a report is complete or correct; validate captured scope,
membership and pagination independently. No verification-aware mode is added
by this extension.

## Run on the developer machine (PowerShell)

From repository root, use actual local port, commit, and disposable clone label
in place of the example values. Use a new output directory for each run; parent
directory must already exist.

```powershell
# From the verified candidate checkout. The running API must match this HEAD.
$commit = git rev-parse HEAD
python scripts/diagnostics/reporting-benchmark/measure_reporting.py `
  --origin http://127.0.0.1:5001 --scenario factory-oee `
  --request F:\FCPerf\factory-oee-request.json `
  --output F:\FCPerf\candidate-smoke --commit $commit `
  --database-label FactoryConnect_V1_Perf_Candidate --confirm-disposable `
  --warmups 1 --samples 3
```

Repeat for factory-downtime and its captured body. A 3-sample run is a smoke
test, not P95 qualification. Run 20 measured samples plus warm-up for latency
acceptance. Use --baseline F:\FCPerf\baseline\summary.json on the candidate
run to compare against a successful fixed-state baseline captured using this
same runner and exact request bytes. The runner can be copied separately to
an older checkout for the baseline without rebuilding the old application.
Confirm matched hardware, cache conditions, clone contents, service builds
and workload; the supplied commit and database label are operator attestations.

Each run saves request.json, successful response bodies and summary.json
containing monotonic client request elapsed milliseconds (including body
transfer), UTC times, response and structural SHA-256 fingerprints, W3C trace
IDs, nearest-rank P95 of measured successful responses and target result.
JSON canonical comparison ignores object property order and equivalent decimal
spellings, preserves arbitrary decimal precision, null/zero, booleans, array
order and all returned fields; it is not a substitute for validating report
scope and numerical correctness. A changed response even during warmup fails
fixed-state equivalence. Failures stop the run, and non-200 bodies are not
persisted. The socket timeout is not an overall wall-clock deadline.

Exit 0 means stable complete samples and no evaluated target/equivalence
failure. A smoke or no-target run has latencyPassed=null, NOT performance PASS.
Exit 1 indicates failed HTTP/response, unstable results, failed target or
baseline mismatch. Exit 2 is refusal or incomplete local setup. A factory
downtime latency target has not yet been agreed, so only timings are recorded.
Factory OEE target is under 5000 ms; individual shift/day/downtime under 1000 ms.
Only apply these to the specified roadmap workloads, not arbitrary queries.

Use each sample trace ID in the server logs to compare started
containment.publication.verify, historical.read.validate and historical.sql.execute
spans (count only started spans; retries must remain visible). Verify the
actual incoming trace ID reaches the API; if a gateway replaces it, correlate
using server request logs instead. Record full-history read counts with the
same instrumentation used for the original 425-read measurement, rather than
equating all SQL commands or all spans with full-history loads. Capture server
request duration, SQL command/row counts, SQL waits/blocking, transaction
duration and CPU/memory separately. Do not sum overlapping nested spans.
If original comparable evidence is missing, mark comparison unqualified.

Concurrent acquisition/reporting is a separate controlled clone experiment:
do not apply fixed-state response equality to advancing source cuts. Verify
durable checkpoint progress, reporting correctness, contention and recovery
independently. This runner does not qualify production, automatically verify
database identity, or reproduce the Gajra-sized workload in CI.

Latency summaries include minimum, median and maximum successful measured
request latency (excluding warmups and failures). P95 is null until at least
20 measured requests succeed. Successful samples include responseBytes.

## Opt-in verification-aware comparison

Use `--verification-aware` only for `machine-day` or `machine-shift` metric
pages. Strict comparison remains the default. The mode preserves original
response files and fingerprints, and checks chronological Pending to Verified
transitions across warmups, measured samples and the previous run's final
response. All other fields, item order and continuation tokens remain exact.
Invalid or unknown status, incomplete bound identity and regressions fail.
Strict and verification-aware baselines cannot be mixed. Keep all original
baseline response files alongside summary.json. Independently verify the
same disposable database and chronological run order before comparing runs.
Aggregate reports remain strict. This is not an independent integrity audit.

Use strict mode for fixed-state runs. For worker runs, capture a fresh
verification-aware baseline with this version. Replay requires the original
request.json, matching database label, complete ordered warmup and sample
files, and per-sample normalizedSha256 alongside the original fingerprints.
A prior comparison that failed equivalence cannot seed another comparison.

## FC-PERF-03G.7C — administrator verification/reporting overlap

This intentionally narrow Windows-only qualification accompanies the HTTP
benchmark; it does not change the normal runner. It is pinned to application
checkpoint `7bec94c5de579d4ba11ed66a47321d51f04b2743`, the restored
`FactoryConnect_V1_Gajra_Work` clone on `.\FCINVENTORY`, and the accepted
two-machine 2026-10-28 production-day-shifts request and response fingerprints.
Run before committing this diagnostic-only patch. It needs Python 3.9+,
Windows PowerShell, Git and SQL DMV permissions, with the API and dashboard
already running on literal IPv4 loopback ports 5080 and 5090.

From the repository root:

```powershell
$base = Join-Path $env:TEMP 'FC-PERF-03E-8C-4B-20261228-185544'
python -B -m unittest discover -s scripts/diagnostics/reporting-benchmark -v
python -B scripts/diagnostics/reporting-benchmark/qualify_admin_overlap.py --baseline $base --check-baseline
python -B scripts/diagnostics/reporting-benchmark/qualify_admin_overlap.py --baseline $base
```

The offline check recomputes all four original response fingerprints; no
HTTP or SQL runs. For the live run, operator-confirm the running build and
disposable clone, reporting-only mode (Edge stopped), diagnostics off,
`HistoricalVerification__Enabled=false` (automatic discovery disabled), and
no other users/jobs. The SQL Server administrator dispatcher is independently
registered and does not require the automatic discovery flag. Retain the
accepted status-aware reporting settings. Do not change timeouts, migrate,
or run on production. Log in when prompted, copy the session value, and close
Firefox without signing out. The helper strips one cookie-name prefix and
clears the clipboard; it never writes the token into its evidence or command
line. It checks API SQL session identity and both listener owners at preflight,
before each submission, and at final reconciliation, requiring at least
1000 MB free RAM at submission. Effective runtime settings and running binary
identity remain operator attestations; SQL counts also detect other completed
verification work.

The live run writes ten immutable, single-target **Reverify** requests using
the existing administrator API for the already verified GG-003 production-day
OEE archived result. One request is outstanding at a time. After one report
warmup, each request is followed by ten serial shift report samples paced
with a 600 ms delay after each sample, then bounded progress polling until
terminal. Only a fresh 202 receipt and Completed/Verified progress qualify.
No retries or cancellation are issued by the helper. The request IDs are
persisted before submission. A failure stops new submissions; an outstanding
request may still finish. Inspect the saved ID via the administrator screen
or read-only SQL before deciding on another run.

PASS requires all 100 measured responses to match the exact strict reference
fingerprint, nearest-rank P95 below 2000 ms, ten completed requests with one
distinct exact Verified attempt linked to each, and global deltas of exactly
ten requests, attempt links and completed attempts. At least three distinct
durable attempt intervals must overlap measured HTTP intervals by more than
5 ms; every matched report must be below 2000 ms. Queue time, terminal
progress alone, and warmup overlap do not count. Low overlap means
inconclusive, not a performance pass. No synthetic load or history changes
are used other than the intended append-only administrator requests and
verification attempts. The helper saves private evidence under a new temp
directory including partial results on handled failure. Share the summary
only after reviewing it; keep authenticated response captures private.
This does not establish production, sustained concurrent acquisition, or
cross-endpoint qualification. SQL timestamps and HTTP UTC windows rely on the
same local host clock, and the prior three-sample reference is a correctness
baseline, not a P95 comparison.
