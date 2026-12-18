# ADR-009 — Domain isolation and measurable quality gates

**Status:** Proposed team baseline  
**Drivers:** NFR-1–6; brief §3.4/§4

## Context

Team needs independent development and grading evidence, not just code coverage.

## Options

| Option | Benefits | Trade-offs |
|---|---|---|
| End-to-end tests only | Realistic | Slow, poor isolation and diagnosis |
| Unit tests only | Fast | Misses transaction, SQL and protocol behavior |
| Layered test pyramid + contract/architecture tests | Independent domain and real integration evidence | More test fixtures/CI effort |

## Decision

Domain free of infrastructure, injectable clocks/ports; module contract fakes; real PostgreSQL/API and mock-biller integration; broker failure and performance tests. CI reports domain line coverage above 70%, tests eight hard cases and captures TDD commits.

## Consequences and verification

No claim of results until measured. Freeze contracts and fixtures before parallel coding; test negative paths, verify benchmark profile and v2 path diff.
