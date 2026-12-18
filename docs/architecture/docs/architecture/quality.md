# Quality analysis and Phase 2 delivery

## 1. One-page architecture quality analysis (report-ready draft)

**Performance.** A layered modular monolith avoids network hops for coordinated ledger, fraud, fees and payment operations. One shared PostgreSQL transaction commits related changes and removes distributed compensation from the critical financial path. Short database transactions, indexed unique keys, atomic conditional updates/row locks and nonblocking external I/O reduce contention. Separate workers and bounded concurrency per biller prevent a slow biller from consuming all execution capacity. The major bottlenecks are hot-wallet serialization, system counterpart/fee account contention, database connection pool and external latency. Measure them before tuning. A single shared ledger account can become a hot row; if observed, partition system counterpart accounts by biller or approved bucket while preserving balanced journal and nonnegative natural-balance invariants. Do not weaken correctness to achieve throughput. At 100 TPS and 4 s response time, about 400 AquaCo operations may be in flight; TopUpNet's minute-scale callbacks require durable pending work, not thousands of blocked threads. Sustained *completed* TPS is measured after warm-up, not accepted API requests.

**Availability.** A monolith and shared database simplify local deployment but remain shared failure domains; they are not high availability by themselves. Per-biller bulkheads, bounded queues, circuit breakers, timeouts and normalized failure semantics isolate individual outages. Keep financial DB transactions independent of external I/O. Store durable dispatch claims and status query schedules; preserve holds on uncertainty. RabbitMQ outage does not prevent financial commit: outbox events wait for relay, and notification/reconciliation delays are visible. Separate liveness, core readiness and per-provider/broker degradation so one outage does not mark the whole host unavailable. Monitor backlog, age of Unknown payments, callback duplicates, ledger reconciliation, DB latency and dead letters. Restart recovery is tested; full DB/host loss requires backup/restore, not claimed as solved by this architecture.

**Modifiability.** Business boundaries and canonical DTOs hide external protocols. One logical adapter per biller reuses protocol/config primitives; new compatible billers can be configured, while unfamiliar protocol behavior can be implemented inside Integration. The catalog is dynamic data, fee rules and limits are configuration, and payment code contains no biller-name branches. ElectroCo v2 changes only its adapter/config and corresponding mock/contract tests. Module-private schemas and public contracts limit ripple effects. Event transport abstraction permits the mandatory in-process → RabbitMQ evolution without rewriting core payment, ledger or domain models. Cost: additional interfaces, transaction coordination, versioned events, reliable delivery and configuration validation; use these only where justified. Independent module tests and CI dependency checks guard the boundaries.

## 2. NFR traceability and evidence plan

| NFR | Architectural mechanisms | Acceptance evidence (not yet executed) |
|---|---|---|
| NFR-1 Correctness | Unique idempotency + fingerprint; durable execution claim; exact state machine; shared DB TX; nonnegative projections; balanced postings; idempotent outcomes | Concurrent same-key submissions; two different keys on low wallet; duplicate and conflicting callbacks; callback vs status query race; crash after dispatch claim; zero duplicate posting or negative balance; journal debit=credit and projection match. |
| NFR-2 Performance | Nonblocking I/O, short TX, indexed lookup, per-biller workers, asynchronous NOT/REC | >=100 fully completed payments each second for 60 consecutive measured seconds; >=6,000 committed completions, with ledger/audit; report workload mix, latency, hardware, versions, warmup/drain, failures and throughput buckets. |
| NFR-3 Resilience | Per-biller circuit/bulkhead/queue, bounded timeouts, isolated retry, outbox independent of broker/provider | During outage of one biller under load, zero failures of valid healthy-biller payments attributable to that outage; test each biller down, SMS outage, broker outage/recovery, backlog bounded. |
| NFR-4 Modifiability | Canonical DTOs, generic catalog, logical adapter per biller, configuration | Add mock biller using supported protocol with config or adapter only; git diff proves zero changes to other production modules. ElectroCo v2 separately verified. |
| NFR-5 Auditability | Transactional append-only audit with sender/receiver/actor/correlation; ledger journal | For every financial transfer in test workload, exactly one matching audit record per movement; 100% coverage; admin audit coverage; attempt normal update/delete denied; audit write failure rolls back financial mutation. |
| NFR-6 Testability | Isolated domain, injectable clock/ports, fake contracts, real DB integration tests | CI coverage >=70% domain line coverage (target above 70% to satisfy Phase 2 grading wording), report denominator and exclusions; no infrastructure counted as domain. |

### Benchmark protocol

Use three mock billers with normal brief latencies (ElectroCo <1 s, AquaCo 2–4 s, TopUpNet accepted then callback minutes later) and documented deterministic distribution. The exact workload mix, hardware and mock callback delay are benchmark configuration, not instructor-mandated numbers. Run a documented live-biller profile and a mixed profile that includes TopUpNet; for mixed profile, warm up long enough to reach steady-state callback completions. Keep generating valid arrivals at sufficient rate; measure committed `Completed` transitions (unique refs) in consecutive one-second bins across a continuous 60-second window after warm-up. Ensure funding and distinct verified/basic accounts obey limits/velocity rather than disabling rules. Exclude notification delivery from completion definition but verify eventual processing and record queue lag. Record p50/p95/p99 confirmation-to-completion latency, admission latency, error/rejection reasons, pool saturation, per-biller throughput, pending age and CPU/memory. Drain after the test and reconcile all holds; distinguish pending from definitive failures. Do not claim measured throughput until actual run results are attached.

For failure isolation, use an otherwise identical healthy baseline and fault one biller while keeping healthy biller traffic valid; compare per-biller success, latency and backlog. No shared queue starvation or leaked connections. Bounded queues may reject overloaded requests before admission with explicit reason; tests must provision capacity for valid healthy workload so such rejections are not used to disguise NFR-3 failures.

## 3. Eight mandatory hard-case tests (brief §2.7)

| ID | Test arrangement | Required assertions | Owner(s) |
|---|---|---|---|
| HC1 | Repeat same confirmation key concurrently and after completion | One payment/ref, hold, dispatch attempt and charge; same/current response | PAY + AW + INT |
| HC2 | ElectroCo response after 12 seconds | Unknown at 10 s, full hold retained, no execution resubmission; later authoritative resolution via status | INT + PAY |
| HC3 | AquaCo definitive error | Failed then Refunded history, exact hold release once, failure notification intent with reason | PAY + AW + NOT |
| HC4 | Two different-key payments, wallet covers only one | One proceeds, one Rejected; zero negative balance, exact balanced journal | PAY + AW + RISK |
| HC5 | SMS provider down on successful payment | Completed remains final, initial failure plus 3 retries then Undelivered; no payment rollback | NOT |
| HC6 | Duplicate TopUpNet success callback | Acknowledged duplicate + logged; one completion/capture/commission and one local delivery intent per channel | INT + PAY + NOT |
| HC7 | Settlement file lists payment recorded as Failed/Refunded | Difference report visible to support; no illegal terminal transition or automatic re-charge | REC |
| HC8 | Add a new mock biller | Existing module contracts and production code untouched; only Integration/config and new test/mock fixture | INT + CAT |

Additional architecture integration tests: fail audit insert and ensure rollback; fail AW reserve after risk approval and ensure no leaked capacity; ensure sixth concurrent qualifying attempt blocks atomically and duplicate does not count; fee change requires reconfirmation; agent unregistered beneficiary charged to agent; top-up cannot overdraft; delayed/duplicate broker message and process restart; broker unavailable while payment succeeds; incomplete settlement cannot release Unknown; role restrictions; ElectroCo API v2 exact amount/signature. Use real PostgreSQL integration tests for transactions, not only in-memory tests. Unit tests isolate domain, deterministic clocks, fake external interfaces. Architecture tests enforce allowed module references, no provider/broker dependencies in Domain, no private schema cross-access.

## 4. Functional coverage

| FRs | Architectural owner and verification |
|---|---|
| 1–2 | AW registration/verification; notification event; role tests |
| 3–5 | AW wallet history, agent top-up and ledger/projections; transaction tests |
| 6–7 | CAT dynamic catalog and admin configuration; generic schema tests |
| 8–9 | PAY inquiry + confirmation, CAT/INT/FEE/RISK/AW; workflow tests |
| 10–14 | PAY/INT idempotency, lifecycle, hold/release, timeout, callbacks; HC1–4, HC6 |
| 15–16 | INT protocol isolation, FEE configured rules; contract tests and v2 change |
| 17 | Agent-funded payment, FEE commission + AW posting in T3 |
| 18–19 | RISK amount/daily limits and velocity; concurrency tests |
| 20–21 | Support history (host/PAY + evidence queries) and independent blocks |
| 22–23 | NOT SMS/push, email channel/retries; HC5 |
| 24–25 | FEE/RISK runtime config + AUD atomic records; admin tests |
| 26 | REC daily settlement report and support controlled resolution; HC7 |
| 27 | Optional completed-payment refund, separate lifecycle; conditional reversal contract |
| 28 | Optional daily totals projection and admin query |

## 5. ElectroCo v2 change request (brief §2.4 and §4)

Baseline first implement ElectroCo v1. Then apply a separate change commit for v2. All requests must be signed, field names change, amounts expressed in piasters rather than pounds. The instructor does not supply exact v2 field names/signature algorithm in the brief; mock wire contract must define them with the team (or instructor). Do not invent them as instructor facts.

| Change | Allowed production-code scope | Evidence |
|---|---|---|
| Renamed wire fields | INT / ElectroCo mappings | Request/response serialization contract tests |
| Pounds → piasters | INT / ElectroCo amount conversion | 352.50 EGP ↔ 35,250 piasters round-trip, reject invalid minor-unit precision; canonical EGP unchanged |
| Request signing | INT / ElectroCo signer or configuration | Mock verifies signature for inquiry, execution, status and other requests required by wire contract; secrets excluded from repo |
| API version | INT / ElectroCo config | Toggle configured endpoint/version without changing PAY/AW/FEE/RISK/CAT/NOT/REC/AUD |

Mock server and corresponding integration tests must be updated to exercise v2; distinguish these from PayLink production modules in diff report. List actual changed paths after implementation; the architecture cannot assert a diff before code exists. Run same core tests without editing their contracts. CI check path-based diff for unrelated production modules and verify canonical contract unchanged.

## 6. Pattern opportunities and evidence

| Candidate pattern | Real problem | Owner discretion / evidence |
|---|---|---|
| Adapter | Each external biller has incompatible protocol | INT decides concrete classes and reuse |
| Factory | Select logical adapter from registered biller config | INT chooses factory or DI-backed registration |
| Strategy | Fixed/percentage/tier/promotion fee rules | FEE chooses strategy organization |
| State | Strict payment lifecycle transitions | PAY designs state handling; exact transition table mandatory |
| Chain of Responsibility | Limit, velocity and blocked-account checks | RISK designs rule pipeline with atomic admission |
| Observer (additional) | Decoupled payment outcomes | NOT/REC/event infrastructure |
| Command (additional) | Durable status re-query jobs | INT decides job implementation |

At least five genuine patterns required; these are proposed, not claims of implemented patterns. For each selected pattern document problem, before code, AI refactoring prompt/answer, critique, final code and repository folder mapping. Demonstrate red → green → cleanup commit sequence for at least 3 features (e.g. duplicate key, wallet race, duplicate callback). Assign owners early so evidence is not recreated retrospectively.

## 7. CI/CD, local deployment and submission checklist

| Assignment obligation | Implementation/evidence |
|---|---|
| ≥6 modules, own interfaces/tests | Nine modules in baseline; test project/package per module |
| Relational DB ≥10 tables | PostgreSQL schema ownership; committed migrations, repeatable startup |
| ≥20 REST endpoints + OpenAPI | Proposed routes in communication.md; generated OpenAPI from implementation |
| Dockerfile per runnable component | API, each mock (or shared reusable mock image with separate service config), notification mock; upstream PostgreSQL/RabbitMQ images |
| Compose initial then evolved | Initial API/DB/mocks; evolved broker with durable volume and credentials; health checks and migration readiness |
| Every push | Restore/build/lint/test, domain coverage, image build, publish reports |
| Main deployment | Local runner or documented local Compose path; versioned images, migration job, health checks; protect main and PR review |
| Rollback | Restore last known-good image; backward-compatible migrations or tested DB restore plan; do not drop financial data; verify health |
| Architecture evidence | Baseline/evolved diagrams, ADRs with >=2 options, quality analysis, broker running in Compose |
| Test evidence | Eight hard cases, integration API + DB tests, NFR reports and coverage, TDD history |
| v2 evidence | Actual file diff and tests, core modules unchanged |
| Final report | Maximum 15 pages, architecture/patterns/tests/pipeline/AI lessons; one-page deployment comparison |
| Demo | 8 min: successful bill, failed hold refunded, pipeline deployment |
| Prompt log | >=5 new entries incl >=5 rejected/fixed suggestions with reasons; AI in commits as instructed; teammate PR review |
| Submission | Tag `final`, upload one PDF report by Friday 18 December 2026; TA grades tagged version |

A local Compose deployment uses a team laptop, minimal direct hosting costs, limited scaling and local single-point risk. Compare to two cloud options in final report: VM (monthly compute/storage/network estimates, manual operations) and managed containers (usage-based compute, managed orchestration, possible managed DB/broker costs). Actual pricing requires dated evidence for selected region/workload; no invented prices. Operational comparison is not a requirement to deploy to cloud. The final delivery is a working implementation, not just these architecture artifacts.
