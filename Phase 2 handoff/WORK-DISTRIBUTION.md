# PayLink — Phase 2 work distribution

Architecture: provisionally accepted for development, pending any outstanding team review comments. Source: the architecture package, particularly `docs/architecture/README.md` §§3, 6, 10–12, `contracts.md`, `communication.md` and `quality.md` (inside the uploaded architecture directory). No module internals are prescribed here.

Each member chooses one of the following four packages. All four start from the same merged foundation. The numbers identify work packages, not an implementation order. The lead coordinates the shared foundation and DevOps separately; these tasks should be counted against the lead's capacity, not silently added to an already full business package.

## Allocation

| Part | Modules | Branch | PostgreSQL schema ownership (proposed names) |
|---|---|---|---|
| 1 — Financial Foundation | Accounts & Wallet (AW), Audit (AUD) | `feature/financial-foundation` | `accounts_wallet`, `audit` |
| 2 — Payment Engine | Payment Processing (PAY), Fraud Checks (RISK) | `feature/payment-engine` | `payments`, `fraud` |
| 3 — Biller Platform | Biller Catalog (CAT), Biller Integration (INT) | `feature/biller-platform` | `catalog`, `integration` |
| 4 — Pricing & Events | Fees & Commissions (FEE), Notifications (NOT), Reconciliation (REC) | `feature/business-events` | `fees`, `notifications`, `reconciliation` |

Shared technical schema(s) belong to the common infrastructure, not to an arbitrary module. Physical names are proposals for the foundation PR, not requirements from the instructor.

## Part 1 — Financial Foundation

| Work | Done when |
|---|---|
| Identity, roles and verification (FR-1/2) | Customer registration, mobile verification, login, controlled staff/agent provisioning, role authorization and verification review work. Verification intent is durable and independent of SMS delivery. |
| Wallet queries, agent top-ups and simulated agent funding (FR-3/4/5) | Available/held balances and history agree with ledger; agent transfer cannot overdraw; funding is auditable and idempotent. |
| Double-entry journal and holds (FR-5/12/17) | Reserve/capture/release operations are atomic, balanced and idempotent; fee and agent commission credits happen in capture; no direct balance overwrite. |
| Audit (FR-25) | Append-only financial and administrative records; actor/sender/receiver/time/purpose present; financial/admin audit participates in caller transaction. |
| Module-owned APIs, migrations, fixtures | AW and AUD routes in communication.md, module registrations, schema migrations, integration tests with real PostgreSQL. |

Contracts to consume: AUD (from AW); shared transaction, event, actor, clock abstractions. Do not implement payment lifecycle, commission calculation, limit policy or notifications. Publish VerificationRequestedV1. No provider calls in wallet transaction.

Independent tests: exact-balance boundary, simultaneous holds, top-up overdraft, journal balance, idempotent capture/release, audit rollback, role checks. Lead TDD evidence: wallet concurrency or insufficient-funds reservation. Pair with Part 2 for HC1/3/4 and Part 4 for registration notification.

## Part 2 — Payment Engine

| Work | Done when |
|---|---|
| Inquiry and confirmation (FR-8/9) | Composes catalog, integration and pricing; changed quote requires reconfirmation; no financial effects on inquiry. |
| Idempotency and lifecycle (FR-10/11/12) | One logical payment per key/fingerprint/actor, valid transitions only, durable dispatch intent, authoritative hold and state updates in T1. |
| Outcomes, Unknown and support resolution (FR-13/14/20) | Consumes normalized evidence; handles duplicate/late/conflicting results, coordinates T2–T5, holds funds until definitive evidence. Authorized support search and resolution only. |
| Eligibility (FR-18/19/21/24) | Configurable single/daily limits and velocity; atomic capacity reservation, block tracking and release; no duplicate attempts counted; rejection persists required block. |
| Agent-assisted payment (FR-17) | Payer is agent; optional registered beneficiary, required mobile/input data; commission amounts frozen then recorded and credited atomically. |
| APIs, migrations, workflow tests | PAY and RISK routes, exact-ref support query; host-level REC history integration separately; module schemas and tests. |

Consumes AW, CAT, INT, FEE, RISK, AUD contracts and shared infrastructure. PAY owns lifecycle; RISK owns admission rules and capacity; AW alone owns money posting. Publish PaymentHeldV1 (if used), PaymentUnknownV1, PaymentOutcomeV1. Part 2 owns when to dispatch and state change; Part 3 owns the unique execution claim and external transmission. No auto-resubmit of ambiguous claims. Pair on T1/T1R/T2/T3/T4/T5 tests. Lead HC1, HC3, HC4; co-test HC2 and HC6. Candidate patterns: State, Chain of Responsibility. Lead TDD evidence: concurrent duplicate key or invalid state transition.

## Part 3 — Biller Platform

| Work | Done when |
|---|---|
| Generic catalog (FR-6/7) | Admin CRUD, availability, service limits and typed dynamic input schemas; no biller-specific conditions outside Integration. |
| Three required mock billers and logical adapters (FR-15) | ElectroCo REST/JSON, AquaCo SOAP/XML, TopUpNet accepted then callback; canonical outcomes, EGP and stable original reference. |
| Inquiry, durable claim and status jobs (FR-8/9/13) | At-most-once execution attempt, bounded status re-queries 1/5/15 minutes, 10-second initial timeout, configurable separate confirmation deadline. |
| Callback and resilience (FR-14/NFR-3) | Authenticated callbacks, deduplication, persistent evidence; per-biller bulkheads/circuits/timeouts; no retries of ambiguous execution. |
| Settlement (FR-26) | Acquire, validate and normalize settlement files, preserve evidence/completeness; publish SettlementReadyV1. |
| ElectroCo v2 change | First implement and commit v1; then change only ElectroCo production integration/config for renamed fields, piasters and signing; mock/test changes tracked separately. |
| APIs, schema and tests | CAT/INT routes, independent adapters/mocks, tests and per-runnable-component Dockerfiles. |

Consumes AUD; CAT consumes INT capabilities; INT publishes BillerOutcomeObservedV1 (no PAY private or public reference needed). Use common canonical inputs; do not design payment state transitions or financial posting. Define mock wire contracts with Part 2 early, including status semantics and authoritative non-execution. NetCo is optional and deferred. Candidate patterns: Adapter, Factory, Command. Lead HC2, HC6, HC8, NFR-3 and change-request evidence. Lead TDD evidence: duplicate callback or canonical mapping.

## Part 4 — Pricing & Events

| Work | Done when |
|---|---|
| Fees, promotions and commission (FR-16/17/24) | Exact decimal rules, admin runtime updates and versioned quotes, 40% fee commission on successful agent payment, record once in T3. |
| Notification delivery (FR-1/22/23) | Consume verification and payment outcomes; SMS/push receipt and failure, email support; bounded retries and Undelivered; duplicate event no duplicate local intent. |
| Nightly reconciliation (FR-26) | Trigger scheduled comparison; normalized settlement, authoritative cutoff query or verified projection; differences visible to support; no state/money edits. |
| Architecture evolution | Demonstrate initial in-process dispatcher first; replace delivery for NOT/REC with RabbitMQ using shared event abstractions, outbox/inbox, confirmed publish and ack-after-commit; document ADR/evidence. |
| APIs, migrations and tests | FEE/NOT/REC routes, owned schemas, notification mock/provider integration, fault and duplicate-delivery tests. |

Consumes AUD, INT and PAY contracts for reconciliation, AW contact/verification contract when needed. FEE computes/records commission; AW posts credit, PAY coordinates. Report-only REC; support resolution via PAY. Optional FR-28 daily summaries only if core is stable. Candidate patterns: Strategy and Observer. Lead HC5 and HC7; pair on HC3/6 notification assertions. Own RabbitMQ-specific adapter, topology, delivery configuration and evolution PR; the common base outbox/inbox/jobs infrastructure is established in the foundation.

## Assignment-wide evidence

| Deliverable | Primary responsibility |
|---|---|
| HC1 duplicate request, HC3 refusal/release, HC4 simultaneous payments | Part 2 with Parts 1/3/4 as needed |
| HC2 12-second response, HC6 duplicate callback, HC8 new biller | Part 3 with Parts 2/4 |
| HC5 notification outage, HC7 settlement discrepancy | Part 4 with Part 2 |
| Financial correctness and immutable audit NFR-1/5 | Part 1 and Part 2; real DB tests |
| Performance NFR-2, biller outage NFR-3 | Part 3 leads benchmark harness, Part 2 owns payment measurement, all help tune own modules |
| Modifiability NFR-4 | Part 3, contract/diff evidence |
| Domain line coverage NFR-6 | Everyone owns own tests; lead wires CI domain-coverage report (>70% target) |
| Five genuine patterns | Parts 2 (State, Chain), 3 (Adapter, Factory), 4 (Strategy); extra patterns optional; actual implementation and rationale required |
| TDD history for at least three features | Parts 1, 2 and 3 lead one each; Part 4 also encouraged |
| Initial vs evolved architecture and ADRs | Part 4 with lead; baseline tagged before broker evolution |
| OpenAPI, at least 20 endpoints | Each module owner; lead verifies aggregate API |
| Final CI/CD, Compose, health, rollback, deployment comparison | Lead; Parts 3/4 own mock/broker configuration and assist; every owner maintains own tests |
| Final report (≤15 pages), demo (8 minutes), prompt log, `final` tag | All contribute; lead coordinates submission and review |

FR-27 completed-payment refunds and FR-28 daily summaries are optional; no one should delay required work to implement them. Failed-payment release is mandatory. If FR-27 is undertaken later, Parts 1–4 coordinate the existing optional contracts and reversal evidence.

## Common foundation and branch rules

1. Merge architecture review PR with the status explicitly noted as provisional if no approvals exist. Preserve original Phase 1 artifacts. Obtain at least one actual PR review per course rules; silence is not review evidence.
2. Lead/Codex prepares `chore/architecture-foundation`; all review contract signatures, single-project-per-module structure, allowed project graph, shared transaction/event semantics and ownership. Merge only after build/tests and a review.
3. Each member creates their feature branch from the same main commit. Work independently against public `Contracts/` types in the owning module projects and test-only fakes. Commit per feature; use short PRs and sync main regularly. Do not wait for every module to be complete before integrating.
4. Each member owns their two or three module projects (including `Contracts/` and internal implementation folders), module tests and migrations. Changes to published contracts require affected consumers' review, with a coordinated PR. Host registration, global settings and shared infrastructure changes go through lead-coordinated PRs; use additive registrations and unique migrations.
5. Initial architecture runs without RabbitMQ. Preserve baseline evidence before introducing RabbitMQ in the evolved configuration. Test actual PostgreSQL cross-module transactions and full flows after implementations are wired; unit fakes do not establish financial correctness.

## Suggested milestones (deadline 18 December 2026)

| Target | Outcome |
|---|---|
| 7–8 Dec | Select parts, merge foundation and settle unresolved contract shapes/mock protocols. |
| 9–11 Dec | Core module designs, domain tests and first working vertical slice (inquiry → hold → mock result). |
| 12 Dec | Midterm; avoid a critical integration deadline on this day. |
| 13–15 Dec | Integrate baseline, all eight hard cases, v1 → v2 change and event evolution. |
| 16–17 Dec | Benchmark, coverage, deployment/rollback, report and demo. |
| 18 Dec | Final verification, tag and submission before course deadline. |

Dates are proposed internal targets, not promises or measured estimates. The workloads are not identical: Part 1 carries financial/auth complexity, Part 2 workflow and concurrency, Part 3 three mocks and integration, Part 4 event evolution plus three modules. Rebalance support/testing tasks after inspecting existing code. No one should be assigned a part plus all DevOps without accounting for capacity.
