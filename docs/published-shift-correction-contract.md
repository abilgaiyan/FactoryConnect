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
