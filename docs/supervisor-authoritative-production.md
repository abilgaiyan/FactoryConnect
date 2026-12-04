# Supervisor-authoritative production (initial commercial release)

Approved 2026-12-03 for roadmap #171. This is a separate authority mode, not independent CNC reconciliation.

- One ended roster occurrence, one current approved declaration, and a positive effective ideal cycle are required. Completion freezes the declaration, review, quantities and cycle.
- Supervisor quantities are the sole quantity authority in this mode; machine activity supplies time only. Never combine CNC quantities with supervisor quantities for the same occurrence.
- Publication must atomically validate the current completion and approval, reject conflicting accepted populations, and persist explicit supervisor authority provenance. Do not manufacture independent verification records.
- Retry identities must be stable. Reopened, superseded, conflicting or incomplete evidence is held. Published corrections require an explicit replacement contract.
- Existing independent verification publication remains unchanged. Mode selection must be explicit per commissioned scope; no implicit fallback between authorities.
- Reporting consumes accepted quantities and frozen ideal duration with revision-compatible activity operands. Missing evidence is unavailable, not zero. Aggregate compatible operands rather than percentages.

Implementation gates: SQL publication and provenance, automatic completion processing and durable retry, canonical metric admission, management reporting, local end-to-end acceptance. This document does not enable runtime writes or authorize deployment.
