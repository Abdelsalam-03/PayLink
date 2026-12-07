# ADR-005 — Durable idempotency and conservative execution

**Status:** Proposed team baseline  
**Drivers:** NFR-1, NFR-3; FR-10/13/14

## Context

Duplicate client requests, callbacks and ambiguous network outcomes threaten financial correctness.

## Options

| Option | Benefits | Trade-offs |
|---|---|---|
| In-memory deduplication | Low complexity | Lost on restart, races between processes |
| DB unique key + request fingerprint + operation IDs | Durable, concurrency-safe | Requires retention, conflict and actor scoping |
| Blind retry execution | Higher chance eventual delivery | Can double-pay after ambiguous transmission |

## Decision

Persist key/fingerprint, state guards, unique dispatch claim and financial operation IDs. One execution attempt; after ambiguity query original reference only. Never release without authoritative non-execution. Treat duplicate evidence as no-op and audit.

## Consequences and verification

At-most-once internal effects and dispatch attempt; not proof of exactly-once external execution. Conservative crash-before-send can leave Unknown. Mock reference dedupe and authoritative status improve recovery. Verify crash and callback races.
