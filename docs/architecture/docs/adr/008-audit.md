# ADR-008 — Atomic append-only audit

**Status:** Proposed team baseline  
**Drivers:** NFR-5; FR-25

## Context

Every financial movement and administrative change needs immutable attributable evidence.

## Options

| Option | Benefits | Trade-offs |
|---|---|---|
| Asynchronous audit consumer only | Decoupled | Gap between committed money and missing audit |
| Journal-only financial history | Simple | May omit actors/parties and administrative actions |
| Dedicated audit contract in same transaction | Complete explicit evidence, enforce append-only | Additional synchronous DB work |

## Decision

AUD appends records in same DB TX as financial/admin changes; ledger is money source of truth. Include initiating/executing actor, sender/receiver financial account IDs, amount, purpose, timestamp and reference. No normal mutation/deletion.

## Consequences and verification

Audit failure rolls back money/admin mutation. Security invalid attempts recorded on durable rejection path. Database permissions protect normal access, not privileged DBA tamper-proofing.
