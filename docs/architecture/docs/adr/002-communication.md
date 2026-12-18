# ADR-002 — Direct core calls and event-driven evolution

**Status:** Proposed team baseline  
**Drivers:** NFR-2, NFR-3, NFR-4; brief §3.4/§4

## Context

Critical payment decisions need immediate results; notifications/reconciliation must not block payments.

## Options

| Option | Benefits | Trade-offs |
|---|---|---|
| All direct synchronous calls | Traceable, simple | Couples side effects and latency; provider failure can block money path |
| All messages | Loose runtime coupling | Harder immediate validation and consistency; asynchronous financial saga complexity |
| Hybrid | Direct atomic core, decoupled follow-up | Requires clear contracts, transport and failure semantics |

## Decision

Use direct request/response for financial commands and queries; await nonblocking external I/O outside DB transactions; use committed events for outcomes and side effects. Baseline in-process dispatcher, evolve NOT/REC through RabbitMQ.

## Consequences and verification

Maintain stable DTOs and event schemas. Host registers subscribers; no publishers managing subscribers. Show architecture baseline and evolved commits.
