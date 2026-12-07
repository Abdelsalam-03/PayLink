# ADR-007 — Transactional outbox/inbox with RabbitMQ evolution

**Status:** Proposed team baseline  
**Drivers:** NFR-1, NFR-3, NFR-5; §4 evolution

## Context

Need durable decoupled notifications and reconciliation, without payment rollback if broker is unavailable.

## Options

| Option | Benefits | Trade-offs |
|---|---|---|
| In-memory events only | Lightweight | Lost on crash, no durable retries |
| Publish directly during DB transaction | Immediate delivery | Dual-write inconsistency; broker outage blocks money |
| Transactional outbox + inbox + broker | Recoverable, idempotent local consumers | Extra storage, relay, eventual consistency |

## Decision

Initial persistent in-process transport; evolved RabbitMQ for NOT/REC. Enqueue events with producer commit; publish confirm; consumer inbox + work/projection commit before ack. Bounded retry, dead-letter monitoring, stable delivery IDs.

## Consequences and verification

At-least-once delivery, not exactly-once external SMS. Outbox lag visible; consumers use version/idempotency; reconciliation verifies cutoff completeness. Broker separate Compose container; core remains monolith.
