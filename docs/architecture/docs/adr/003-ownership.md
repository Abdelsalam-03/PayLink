# ADR-003 — Exclusive module data ownership in shared PostgreSQL

**Status:** Proposed team baseline  
**Drivers:** NFR-1, NFR-4, NFR-5, NFR-6; brief §4

## Context

Modules need independent ownership without losing atomic financial operations.

## Options

| Option | Benefits | Trade-offs |
|---|---|---|
| Shared tables and cross-module SQL | Easy queries | Tight coupling, uncontrolled mutations and ownership ambiguity |
| Database per module | Strong runtime isolation | Distributed consistency/compensation and migration complexity |
| Shared physical DB, owned schemas | Atomic local TX and modular contracts | Shared DB failure/connection pool; discipline and migration review |

## Decision

Use PostgreSQL 17 shared physically; each module owns schema and migrations, only its public contract can access data. Queries use owner APIs or event projections; cross-module transaction context shared only where approved.

## Consequences and verification

No direct writes/reads of private tables; owner-specific migrations; common coordinator; integration tests and dependency checks.
