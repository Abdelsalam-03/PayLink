# ADR-004 — Atomic shared transactions and balanced journal

**Status:** Proposed team baseline  
**Drivers:** NFR-1, NFR-5

## Context

Holds, capacity, payment state, commission and audit must not disagree under concurrency or failures.

## Options

| Option | Benefits | Trade-offs |
|---|---|---|
| Independent module commits with compensation | Strong local autonomy | Partial financial states, compensation complexity |
| Shared atomic transaction + DB constraints | All-or-nothing invariants, easy rollback | Lock ordering and contention require discipline |
| Balance-only writes | Simple | Cannot demonstrate balanced ledger or immutable history |

## Decision

Use T1/T3/T4/T6/T10 shared transactions. Ledger enforces balanced immutable postings, nonnegative natural balances and stored projections; payment orchestrates, RISK reserves capacity, AUD writes atomically. Use unique constraints + appropriate row locks/conditional updates/version checks. No network I/O inside TX.

## Consequences and verification

Test with real PostgreSQL, duplicate and concurrent operations, rollback on audit failure. Monitor hot account locks and retry only pure DB work. Preserve rejection/velocity effects separately as needed.
