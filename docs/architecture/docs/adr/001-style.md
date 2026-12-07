# ADR-001 — Layered modular monolith

**Status:** Proposed team baseline  
**Drivers:** NFR-2, NFR-4, NFR-6; brief §3.4

## Context

Need independent business modules, local deployment, transactional correctness and a small team.

## Options

| Option | Benefits | Trade-offs |
|---|---|---|
| Layered modular monolith | Low in-process communication cost; straightforward transactions | Shared process/DB failure domains; boundaries must be enforced |
| Microservices | Independent runtime scaling/fault domains | Distributed transactions, network overhead, higher DevOps cost; brief starts with monolith |
| Unmodular layered monolith | Easy initial structure | Weak business ownership and change isolation |

## Decision

One ASP.NET Core host with modules, public contracts, internal layers and explicit dependencies. Evolve selected consumers later, not the core financial transaction.

## Consequences and verification

Compile-time boundary tests; per-module ownership and mocks. Shared runtime is not high availability; scale only after profiling.
