# ADR-010 — Report-only reconciliation with controlled Unknown resolution

**Status:** Proposed team baseline  
**Drivers:** NFR-1, NFR-5; FR-13/26

## Context

Settlement data may be delayed, incomplete or contradict final state; support must see differences.

## Options

| Option | Benefits | Trade-offs |
|---|---|---|
| Automatically rewrite states/balances | Fast closure | Illegal terminal transitions, mistaken refunds on incomplete evidence |
| Reports only, no resolution path | Safe ownership | Unknown funds could remain indefinitely even with evidence |
| Reports + support-authorized domain command | Controlled valid resolution | Human review delay and evidence verification |

## Decision

REC owns nightly comparison/report; PAY alone applies allowed Unknown → Completed/Failed using authoritative evidence verified by INT. Terminal contradictions flagged, never rewritten. Inconclusive evidence retains hold.

## Consequences and verification

Audit support actor and evidence. Use stable cutoff and complete-file verification. Optional FR-27 refund lifecycle is separate; completed state stays final.
