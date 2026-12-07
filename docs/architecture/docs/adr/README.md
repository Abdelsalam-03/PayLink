# Architecture Decision Records

Status: proposed for collective team review, reflecting user-approved direction. Each ADR includes at least two alternatives, trade-offs and consequences. Architecture decisions are not a claim of implementation/test completion.

| ADR | Decision | NFR / requirement |
|---|---|---|
| [001](001-style.md) | Layered modular monolith | NFR-2,4,6; brief §3.4 |
| [002](002-communication.md) | Direct core calls, event-driven evolution | NFR-2,3,4; §4 evolution |
| [003](003-ownership.md) | Exclusive module data ownership/shared database | NFR-1,4,5,6 |
| [004](004-financial-consistency.md) | Atomic shared transactions and ledger | NFR-1,5 |
| [005](005-idempotency.md) | Durable idempotency and conservative execution | NFR-1,3 |
| [006](006-biller-isolation.md) | Configurable logical adapters and fault isolation | NFR-2,3,4; ElectroCo v2 |
| [007](007-reliable-events.md) | Transactional outbox/inbox and RabbitMQ | NFR-1,3,5; §4 evolution |
| [008](008-audit.md) | Atomic append-only audit | NFR-5 |
| [009](009-testability.md) | Domain isolation and measurable tests | NFR-1–6 |
| [010](010-reconciliation.md) | Report-only reconciliation and controlled resolution | NFR-1,5; FR-13/26 |
