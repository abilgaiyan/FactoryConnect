# Published shift correction — proposed contract (#171)

Baseline: 8819daed4ea1ea29097055b90056a063b2ad8d1f. Design only; no runtime activation.

## Verified implementation seams

- SqlServerSupervisorShiftCompletionStore.AppendAsync blocks reopening any exact shift with accepted production.
- SqlServerSupervisorAuthoritativePublicationWriter.PublishAsync rejects overlapping accepted production and allocates a monotonically increasing supervisor source position under a transaction-owned application lock.
- SqlServerSupervisorPublicationSourceReader.ReadAsync validates frozen completion, receipt scope and current completion head; removing the reopen guard alone would invalidate old source replay.
- SupervisorPublicationQuantityEvidenceReader.CreateEvidence maps each publication GUID to distinct quantity evidence and a positive count increment. A replacement cannot be admitted as another ordinary increment. The frozen ideal cycle is not carried by this mapper; reference-time authority remains to be traced.
- SqlServerProductionQuantityTransitionSourceReader reconstructs quantity sources from historical contributions grouped by evidence identity. Replacement behavior is not established by this reader.

## Proposed initial scope

One exact machine/shift, one approved declaration, unchanged production context. Explicit predecessor publication identity, authorized correction reason, immutable original and revised evidence, stale-head rejection, idempotent retries. No destructive edits, negative increments, or bypass of overlap checks. A correction must not become effective until qualified replacement and affected metric publication are supported. Existing reopening restriction remains.

## Acceptance gates before activation

1. Trace quantity fact admission, historical contribution membership and reference-time derivation; establish how a replacement can remove the old effective contribution without erasing historical revisions.
2. Define atomic effective-head transition, durable source ordering, concurrent correction handling and failure/restart semantics.
3. Prove original 450 good + 50 rejected replaced by 460 good + 20 rejected yields 480 total, not 980. Test increases, decreases, zero, unchanged total with changed quality, cycle-only correction, repeated requests and stale predecessor.
4. Verify exact shift, day and historical weighted reports agree after replacement; retain prior revision evidence and prevent mixed revision reads.
5. Verify authorization, audit, rollback, restart and replay at both old and new checkpoints. Reject unsupported scope and conflicting evidence.
6. Add isolated SQL, processor, API and mounted UI acceptance before enabling any correction route. Production deployment requires separate authorization.

This is a proposed contract, not proof that existing processors support replacement. No migration or runtime change is authorized by this document.

## COR-02 implementation boundary

Migration 065 adds a separate non-effective candidate lineage rooted in the original
supervisor-authoritative publication. The original completion, qualification receipt,
accepted quantities and source position remain unchanged. A candidate inherits the
original production scope and stores its corrected operands, actor and reason. Its
revision number is lineage-local, not an acquisition/quantity processing position.
An active authenticated administrator is required at the trusted persistence boundary;
no route or automatic candidate approval is introduced. Exact retries are no-ops,
conflicting IDs and stale candidate heads are rejected. COR-03 must establish qualified
replacement membership and effective-head transition before any quantity activation.
The reporting performance qualification remains open.

## COR-03A — Exact-cut shadow operand proof

The isolated preview reader requires the original frozen, approved supervisor
publication to be the sole matching canonical quantity source at a specific
historical aggregation checkpoint and exact machine/shift. Under the COR-02
lineage lock it rechecks the root and requires the explicitly requested candidate
to be the current lineage head. It returns distinct original and replacement
operands, including the frozen cycle and prospective ideal production seconds.
It never constructs a replacement metric-input fact or allocates a source cursor.
The SQL test writes the original's real metric inputs and aggregation revision,
then verifies 500 original, 480 prospective, 25,000 original ideal seconds and
21,600 prospective ideal seconds, with the canonical cut and aggregate unchanged.
A later candidate makes an older requested head stale.

This is a qualification foundation, not a durable effective-head transition.
COR-03B must bind reviewed replacement membership to a durable transition and
prove replay/rollback and reference-time revision behavior; reporting qualification
remains separate. Do not route the preview to runtime reporting or production.

## COR-03B — Durable reviewed transition preparation

Migration 066 adds an isolated append-only preparation ledger. Each accepted
preparation binds a current candidate, exact original aggregation revision
(foreign-key backed), original/replacement operand snapshots and a distinct active
administrator review. The expected previous prepared head is compared under the
same transaction-owned exclusive lock as candidate append. Identical retries
return the historical receipt without requalifying a superseded candidate;
conflicting retries, self-review, duplicate or stale heads and unavailable proofs
are rejected. A failed preparation transaction leaves no receipt.
The prepared sequence is not an effective sequence: original publications,
quantity input positions, aggregation facts and reference-time revisions are
unchanged. An exact historical receipt can be read without consulting the current
candidate head.

Remaining before any activation: prove reference-time and quantity replacement
membership across a paired immutable reporting cut, verify affected shift/day and
historical OEE results, and require separately authorized activation. The initial
review policy uses a distinct active administrator, with no correction API
exposed. Gajra reporting performance qualification remains open.

## COR-03C — Paired-cut membership qualification

An isolated reader binds a specified durable preparation to the caller's exact
completed aggregation/reference-time pair. It reuses the original frozen
supervisor standard proof and requires complete, resolved quantity and
reference-time membership for the production day. The candidate replaces one
population's complete good/rejected/ideal-duration operands in the shadow
membership; all other day members retain their original identity and operands.
Missing, mismatched, unresolved or duplicated membership fails closed.
The original source identities remain stable, and no candidate metric input,
outcome revision, aggregate, or activation is written. Historical preparations
can be replayed by exact identity and pair without consulting the latest head.

The SQL regression converges the real original reference-time authority, includes
an unaffected second shift (100 pieces, 3000 ideal seconds), and checks the original
500 / 600 shift/day quantities against prospective 480 / 580, along with ideal
seconds 25000 / 28000 against 21600 / 24600. The canonical shift/day aggregate
and reference-time cut remain unchanged. This is paired membership qualification,
not final reporting/OEE qualification or activation.

## COR-03D — Isolated reporting/OEE operand qualification

Read the exact historical SQL component snapshots for every occurrence in the
specified current roster revision and the production day. Require complete
non-overlapping membership, reject availability-scope conflicts, and cross-check
canonical good/produced/ideal-duration operands with COR-03C. Preserve running
and planned time in the shadow view and require shift sums to reconcile with
the direct day operands. Use the existing weighted historical OEE calculator
for both populations; never publish the shadow as an effective metric.

The regression covers original/corrected shift OEE and weighted day OEE,
unaffected occurrence identity, wrong pair/roster rejection, and historical
preparation replay. The implementation deliberately fails closed when a roster
occurrence has no quantity population or when its requested roster revision is
no longer current; it does not invent zero evidence or claim historical roster
storage. This is a machine-day qualification, not line/factory/API activation
or Gajra performance qualification. No schema or runtime wiring changes.

## COR-03E — Published selected reporting qualification

Qualify the reviewed replacement against actual persisted shift reporting
summaries and exact dependency/operand details on a bounded, rectangular
machine-day selection. Bind each selected source to its completed pair and
current roster revision, compare published operands against canonical historical
components and reconcile shift/day membership. Substitute only the reviewed
occurrence, preserving all other selected operands. Calculate line/day,
site/day, historical line/site and selected weighted OEE with the existing
calculator. The selected site is not an assertion of complete factory inventory.

Regression publishes original projections via the normal evaluation/processing
runtime, includes a second machine on an unaffected line, rejects duplicate
selection and wrong reference revision, and verifies selected total 800 -> 780
and original reporting remains unchanged. Missing, empty or changed roster,
unavailable operands and incomplete selection fail closed. This qualification
does not activate replacement processing or expose a public correction route.
Full multi-day, empty roster and restored Gajra performance qualification remain
open; no migration or production deployment.

## COR-03F — Multi-day and explicit unscheduled coverage

A bounded rectangular selection may now include authoritative empty rosters.
An empty machine-day is qualified only at its current published checkpoint and
exact completed pair, with no day contribution (including non-OEE facts) or
published day report. Missing rosters, stale pairs that could hide later
production, overlaps across days, and empty rosters concealing production fail
closed. Empty rosters remain explicit in the qualification; they extend line/site
date coverage, but add no occurrence or OEE denominator. Empty-only groups have
zero operands and unavailable OEE. No production reporting path is changed.

SQL regression establishes two explicit empty machine-days, then advances a
remote machine's aggregation/reference-time/reporting revision for the second
day. Its stale and conflicting empty roster selections are rejected; after
normal roster reconciliation the selected historical production is 1100 original
versus 1080 prospective, with 300 unaffected pieces on the second day and only
one corrected occurrence. Normal historical reporting remains original.
Gajra restored reporting performance remains open; no activation or deployment.

## COR-03G — Replacement operand acceptance and reference-time precision

The non-effective candidate ledger preserves its original decimal(38,12)
cycle evidence. Qualification now rejects a candidate whose cycle or derived
ideal duration cannot be represented exactly in the existing standard and
reference-time outcome decimal(20,6) authority. A failed preparation leaves no
receipt; the raw candidate remains auditable and a later valid successor may
be prepared. Historical qualification also uses this guard. No schema change or
automatic rounding is introduced.

SQL regression traverses durable reviewed successors for increased production,
unchanged total with changed quality, cycle-only changes, scheduled zero
production, all rejected production and exact fractional cycle. Zero production
retains its scheduled occurrence and running/planned operands; quality and shift
OEE remain unavailable, not synthetic zeros. All-rejected production has a
defined zero quality/OEE. Every case substitutes the original population once,
and preserves unrelated machine-day operands, previous preparation replay and
normal published reporting. No effective quantity or reporting activation.

## COR-03H — Durable preparation integrity and current-head qualification

Historical preparation reads use a short serializable transaction and the same
transaction-owned lineage lock as append (shared for readers). They verify the
retained candidate/preparation predecessor prefixes, revision progression, exact
original and replacement operands, and reviewer separation. The original is
rebound to the existing qualified publication; a new preparation is read back
and validated before commit. Structural or operand corruption fails closed and a
failed successor write rolls back. Historical valid receipts remain readable
after a successor or principal deactivation; this is consistency verification,
not cryptographic tamper protection.

A separate current-head read requires both the latest candidate and latest
preparation, and active administrator actor/reviewer authority. Current reporting
qualification checks this before and after the isolated report read. These
checks are point-in-time observations, not a durable activation permit or
a substitute for a future atomic effective-head transition. No reporting worker,
API or UI is wired to this path.

Regression recomposes the stores, rejects stale receipts for current use while
retaining historical replay, distinguishes revoked reviewer authority from audit
history, injects inconsistent retained operands in an isolated database, proves
successor preparation rollback, and requalifies after repair. No original
quantity, reporting or migration changes.
