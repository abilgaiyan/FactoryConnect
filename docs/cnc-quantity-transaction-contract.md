# CNC quantity processing — transaction contract

PR #502. Runtime activation remains gated.

## Existing authority

ProductionQuantityFactProcessingRuntime derives metric inputs from IProductionQuantityEvidenceReader and commits them with its checkpoint using IProductionContextProcessingStore. SqlServerProductionContextProcessingStore appends metric inputs and advances the expected checkpoint in one serializable transaction. Reuse this authority; do not create a second OEE ledger.

The quantity checkpoint is a ProductionContextCheckpoint, not the raw ObservationProcessingCheckpoint. Recovery must use the quantity processor and quantity stream identity, then resolve its raw position against the commissioned acquisition stream. The earlier raw checkpoint recovery helper is not a substitute for this binding.

## Required reader behavior

- Bind the exact commissioned machine, acquisition stream, counter address and quantity stream.
- Read bounded raw intervals; verify retained acquisition publication coverage including empty responses and recovery boundaries.
- Restore the exact raw counter baseline from the last committed quantity position. Do not use the current agent counter as a historical baseline.
- Preserve baseline/reset/invalid observations when advancing progress. A reader returning only positive increments cannot independently checkpoint a trailing zero or invalid interval; introduce an explicit progress contract before enabling this reader.
- Stop on unqualified continuity or unresolved context; do not silently advance across unknown production.
- Resolve one shift and production context. Do not attribute an increment spanning ambiguous shift/context boundaries without a qualified attribution rule.
- Emit deterministic evidence identities bound to machine, raw stream, instance, sequence and position. Reject overflow of the existing Int32 quantity contract.
- CNC count supplies PartCountIncrement only. GoodQuantity and RejectedQuantity require independent qualified evidence. Never copy demo classification into production.

## Acceptance

Verify atomic metric input/checkpoint commit, rollback, stale checkpoint rejection, restart replay, zero-increment progress, invalid/reset/recovery boundaries, cross-publication gaps, shift/context boundaries and independent quality classification in isolated SQL. Preserve existing supervisor processor identities. Mixed source routing and Gajra commissioning remain separate activation gates.

Publication discovery and bounded verification cost remain unresolved: the current exact evidence reader validates historical prefixes, so per-counter full-prefix reads are not an acceptable scalability design.
