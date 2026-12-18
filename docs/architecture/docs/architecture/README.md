# PayLink — Architecture baseline

**Status:** Proposed for team review · Phase 2 · 6 December 2026  
**Scope:** System/module architecture, public contracts, cross-module workflows, ownership, transactions and mandatory internal constraints. Not a class-level implementation specification.

## 1. Source and decision precedence

The instructor's *PayLink Year Work Project – Student Brief*, §§2–4 (pp. 2–13), is the authoritative assignment baseline. The team's `requirements.md` (FR-1–28, NFR-1–6), `domain-class.puml`, `use-case.puml`, `pay-bill-sequence.puml`, `payment-state.puml`, `refund-sequence.puml`, `database-er.puml`, and refund requirement are the Phase 1 baseline. The user's subsequent explicit decisions refine them; conflicts are listed in §12. No original source has been overwritten.

Approved: shared PostgreSQL transactions, limited double-entry accounting, agent-funded cash top-ups and simulated agent funding, optional customer registration for agent payments, agent wallet and limits, separate optional completed-payment refund lifecycle, report-only reconciliation with authorized resolution, configurable adapters, RabbitMQ evolution, approved fraud/limit semantics, completed-payment benchmark, separate initial/callback timeouts.

Architecture-level choices made in this document (subject to team review, not claimed as prior approvals): module names/contract shapes; separate Audit module; logical PostgreSQL schemas; transaction coordinator, durable dispatch claims, persistent jobs/outbox/inbox; data/authorization and failure semantics. Configuration values not fixed by the brief (callback deadline, quote expiry, retry intervals for notifications, credentials, mock workload mix) remain required configuration or test parameters; no fabricated instructor values. See §11 for the remaining owner-level decisions.

## 2. System design and diagrams

| Artifact | PlantUML source | Purpose |
|---|---|---|
| C4 Level 1 context | [01-context.puml](diagrams/01-context.puml) | People and external systems |
| C4 Level 2 containers | [02-containers.puml](diagrams/02-containers.puml) | Application, data store, mocks, broker |
| Module dependencies | [03-modules.puml](diagrams/03-modules.puml) | Logical ownership and allowed direct dependencies |
| Standard layers | [04-layers.puml](diagrams/04-layers.puml) | Ports, adapters and dependency direction |
| Initial architecture | [05-initial.puml](diagrams/05-initial.puml) | In-process dispatch before evolution |
| Evolved architecture | [06-evolved.puml](diagrams/06-evolved.puml) | RabbitMQ delivery for notifications and reconciliation |
| Payment constraints | [07-payment-components.puml](diagrams/07-payment-components.puml) | Required orchestration boundaries |
| Ledger constraints | [08-ledger-components.puml](diagrams/08-ledger-components.puml) | Atomic balanced journal and audit |
| Biller integration constraints | [09-integration-components.puml](diagrams/09-integration-components.puml) | Adapter boundary and independent resilience |
| Inquiry and payment | [10-payment-flow.puml](diagrams/10-payment-flow.puml) | Normal and uncertain paths |
| Failed-payment refund | [11-release-flow.puml](diagrams/11-release-flow.puml) | Mandatory release, not FR-27 |
| Reconciliation | [12-reconciliation-flow.puml](diagrams/12-reconciliation-flow.puml) | Reporting and controlled resolution |
| Payment lifecycle | [13-payment-state.puml](diagrams/13-payment-state.puml) | Exact assignment states |
| Deployment | [14-deployment.puml](diagrams/14-deployment.puml) | Local runtime and health checks |

One ASP.NET Core host (.NET 10) composes all modules and background workers. PostgreSQL 17 is shared physically; each module owns its logical schema. RabbitMQ is added in the evolved stage, not a replacement for the database transaction. ElectroCo, AquaCo and TopUpNet are independently runnable mock billers; SMS, push and email can use mock providers for local tests. NetCo is optional and excluded from initial scope. A simple CLI/web client suffices; no frontend framework is prescribed.

### Layering and code boundaries

| Boundary | Responsibility | Allowed dependency |
|---|---|---|
| Presentation | REST controllers, request validation, authenticated actor, callback endpoints | Own application/public contract |
| Public contracts | Commands, queries, DTOs, events, documented errors | Stable contract types only |
| Application | Use cases, authorization, orchestration, transaction boundaries, ports | Own domain; own ports; other modules' public contracts |
| Domain | Business rules, invariants, entities/value objects | No database, web, broker or other modules' internals |
| Infrastructure | PostgreSQL repositories, provider adapters, background jobs, broker adapters | Implements own ports; depends inward |
| Host/composition root | DI, routing, migrations, registrations and scheduling | Module registration entry points and infrastructure |

A public contract is a boundary, not necessarily a separate runtime layer. Other modules cannot import a module's entities, repositories, persistence models or controllers. A module may simplify its internal layers when justified. Business orchestration belongs to application services, not controllers or SQL triggers shared across modules. The host wires interfaces, not business logic.

Suggested solution structure (owners can choose project vs package, keeping compile-time boundaries):

```text
src/PayLink.Host/
src/Modules/{AccountsWallet,Catalog,Payments,Integration,Fees,Fraud,Notifications,Reconciliation,Audit}/
    Contracts/  Presentation/  Application/  Domain/  Infrastructure/
src/BuildingBlocks/                 # transaction, clock, event abstractions only
mocks/{ElectroCo,AquaCo,TopUpNet,NotificationProvider}/
tests/{Modules,Integration,Architecture,Performance}/
docs/{architecture,adr}/
```

One logical adapter per biller is required by the brief §3.1. No biller-specific branching, field names or protocol types in Payments, Fees, Ledger or Fraud. DTOs expose identifiers, not mutable domain entities. Shared infrastructure contains no business rules. Direct module calls are request/response (logically synchronous); their C# APIs may return `Task<T>` for asynchronous I/O without changing business ordering. No `.Result`/blocking waits on I/O. See [contracts](contracts.md) and [communication](communication.md).

## 3. Module responsibility and data ownership

| ID / module | Owns business capabilities | Owns logical data (illustrative tables; not final DDL) | FRs |
|---|---|---|---|
| AW Accounts & Wallet | Authentication/authorization, verification, customer and agent wallets, ledger, holds, top-ups, refund postings | `account`, `credential`, `verification_request`, `wallet`, `ledger_account`, `financial_transaction`, `ledger_posting`, `fund_hold`, `top_up` | 1–5, 12, 17, 27 |
| CAT Biller Catalog | Admin CRUD, services, input schemas, service bounds/availability | `biller`, `service`, `input_field_schema`, `catalog_version` | 6–8, 15 |
| PAY Payment Processing | Inquiry/confirmation orchestration, idempotency, state/history, financial workflow, optional refund case lifecycle | `payment`, `payment_event`, `payment_request_key`, `payment_dispatch_intent`, optional `refund_request` | 8–14, 17, 20, 27 |
| INT Biller Integration | Protocol mapping, inquiry, execution, status re-query, callback authenticity, independent failure isolation, settlement acquisition | `biller_request`, `execution_claim`, `biller_callback`, `biller_retry_job`, `settlement_import` | 8–9, 13–15, 26 |
| FEE Fees & Commissions | Configured fee rules, promotions, commission calculation/record, amounts snapshot | `fee_rule`, `promotion`, `agent_commission`, `pricing_version` | 8–9, 16–17, 24 |
| RISK Fraud Checks | Single/daily limits, velocity, support/automatic blocks, atomic capacity reservation | `limit_policy`, `daily_usage`, `limit_reservation`, `velocity_attempt`, `account_block` | 9, 18–19, 21, 24 |
| NOT Notifications | Templates, channels, verification messages, delivery retries/deduplication | `notification`, `notification_attempt`, `notification_template` | 1, 22–23 |
| REC Reconciliation | Nightly comparison, discrepancy reports, support review, optional daily summaries | `reconciliation_run`, `discrepancy`, `payment_projection` (evolved), optional `daily_summary` | 20, 26, 28 |
| AUD Audit | Append-only financial and administrative audit trail | `audit_record` (or separate financial/admin tables) | 11, 20, 25, NFR-5 |
| Technical infrastructure | Transaction coordination, reliable transport, jobs, migrations, health | outbox/inbox/delivery tables in producer/consumer or infrastructure schemas | NFR-1–6 support |

The Accounts & Wallet module fulfills the assignment's required module; its Identity and Ledger public areas are separate contracts, not separate services. Audit is an additional module. Fraud and Reconciliation are included even though the brief calls them extra; the final architecture evolution and hard cases require reconciliation. Optional FR-27 and FR-28 are extension points, not required core implementation. The table exceeds the assignment minimum of 10 relational tables without prescribing how owners normalize every entity.

### Ownership rules

- Each table has one writing owner; no cross-module SQL queries or mutations in business code. Query through owner's API or consume an explicitly versioned projection. Each owner controls migrations for its schema. No cascading deletes across module boundaries; cross-module IDs are stable opaque identifiers. If database foreign keys across schemas are chosen, migration coupling requires review; do not use them as an application integration mechanism.
- Audit records store actor, sender/receiver and reference snapshots, not a join across unrelated entities. The journal is financial source of truth; wallet balances are projections, not independently mutable values.
- PAY stores immutable confirmation snapshots: initiator, optional customer account, payer wallet, biller/service identifiers, beneficiary contact, normalized bill identifier/inputs, bill amount, fee, total, commission terms, versions, status, reference. Do not store raw secrets or unnecessary sensitive biller data. Payment history is composed through module queries, not by accessing their tables.
- CAT owns business configuration (required fields, activation, min/max); INT owns technical configuration (URLs, auth, protocol, field/unit/error mapping, signing, callback rules). Biller identifier binds the two. Admin CRUD changes data, not code. Integration configuration and catalog seed data are the permitted onboarding changes; fee policy uses generic existing strategies or service rules configured as data. New fee algorithms are a different change request, not silently required by adding a biller.
- FEE owns commission records; AW alone moves money. RISK owns block policies/usage; AW owns account active/verification/roles. RISK can query AW through its public contract; AW does not depend on RISK. Support blocks and automatic velocity blocks are independent. PAY owns state transitions; nobody else writes payment status.

## 4. Financial model and invariant

All money is EGP, represented by C# `decimal` and PostgreSQL exact `numeric`, never float/double. Persist amounts at an agreed minor-unit precision (2 decimal places for EGP); rounding mode for percentages must be explicitly agreed in module tests before contracts freeze. Wire amounts are exact decimal values; only INT translates to external piasters or other representation. No negative spendable, held, or system natural account balances. Financial transactions are immutable; corrections are new postings, not edits.

Use balanced debit/credit postings in a journal. Available and held wallet subaccounts are liability accounts; system funding clearing asset, biller payable liability and fee revenue provide counterpart accounts. The stored balance is the sum of postings according to account type (debit-normal for assets, credit-normal for liabilities/revenue), not a raw signed global sum. Opening balances start at zero; simulated funding credits wallets against a clearing asset, with no real card details or external money creation beyond the explicitly simulated source. Actual bank settlement is outside core scope (settlement file comparison does not itself transfer cash).

| Operation | Debit | Credit | Required atomic effect |
|---|---|---|---|
| Simulated agent funding | Funding clearing asset | Agent available | Create funding journal + audit |
| Cash top-up | Agent available | Customer available | Transfer funds once; agent cannot overdraft |
| Hold total T | Payer available | Payer held | Create hold; consume reserved limit capacity |
| Complete bill B and fee F | Payer held T | Biller payable B; fee revenue F | Consume exact hold; record payment outcome |
| Commission C = 40% of fee (if agent) | Fee revenue C | Agent available C | Credit exactly once in same completion transaction; net fee F-C |
| Failed payment release | Payer held T | Payer available T | Release exact hold once; restore daily capacity |

Example: customer available 500 EGP; hold 352.50 yields 147.50 available / 352.50 held. Completion debits held 352.50, credits biller payable 350 and fee revenue 2.50. Agent payment credits 1.00 commission from fee revenue if applicable. Every batch sums debits = credits and every account stays non-negative in its natural balance. Journal operation IDs (payment ref + operation kind, or top-up idempotency key) prevent duplicate posting even if called directly twice. AW rejects arbitrary unbalanced requests, mismatched hold amounts, or consumption/release of terminal holds. Application orchestration cannot bypass these checks.

Each individual transfer (including each split leg) records an immutable audit record: audit ID, financial transaction ID, posting/transfer ID, correlation/payment reference (nullable for top-ups), initiating actor (account + type), executing actor (system/support, where different), sender and receiver financial account identifiers and types, amount/currency, timestamp and purpose. Administrative records carry target type/ID, before/after and reason; sender/receiver not applicable. Store in same DB transaction as mutation, with restricted append-only permissions and no normal UPDATE/DELETE. This is application/database immutability, not a claim of cryptographic tamper-proofing against a privileged DBA.

## 5. Business rules and payment semantics

| Rule | Baseline |
|---|---|
| Roles | Single role per account: Customer, Agent, Support, Product Administrator. Only customers/agents own wallets. |
| Registration | Customer mobile verification; basic/verified tiers. Staff and agent provisioning is authorized, not public self-registration as privileged roles. |
| Agent-assisted payment | Agent initiates and funds from own wallet, agent limits apply. Customer account optional; biller identifier and mobile number required. Agent receives commission. Cash between agent and beneficiary is external to digital ledger. |
| Top-up | Authorized agent transfers from its available funds to a registered customer wallet; initial agent funding simulated and audited. |
| Amount | Single-payment limits 5–10,000 EGP on bill amount, excluding fee; also enforce service bounds. |
| Daily capacity | Basic 5,000 / verified 30,000 EGP including fee, Cairo calendar day. Holds/Unknown consume capacity; failed released payment restores original day's capacity (not today's). Successful payment remains counted. |
| Velocity | Distinct eligible attempts, rolling 60 seconds; sixth qualifying attempt blocks 10 minutes. Duplicates do not count. Support and velocity blocks independent. |
| Fees | Electricity/water 2.50; mobile 1.5%, min 1; internet 2 up to 200, 4 above (rule available even if NetCo excluded); configured zero-fee promotion. Commission 40% of service fee on completion. |
| Inquiry | No payment or hold/ledger mutation; show amount, fee, total. On confirmation recalculate/revalidate quote; if changed, require new explicit confirmation. Persist accepted terms with payment. |
| Timeout | 10 seconds for initial live request. No answer => Unknown. TopUpNet accepted => SentToBiller awaiting callback; configurable final callback deadline, then Unknown. |
| Status re-query | 1, 5, 15 minutes after entering Unknown; original reference; no resubmission. Inconclusive result => stay Unknown. |
| Notifications | SMS and push on success/failure for eligible recipient; SMS/email retry three times after initial failure, then Undelivered. Agent receipt and beneficiary SMS; push only if registered destination exists. |
| Reconciliation | Nightly compare authoritative settlement data, report differences; Support can authorize only valid Unknown resolution through PAY; no direct balance/state edits. |

Exact state transitions follow brief §2.5 (diagram 13). `Failed` denotes definitive non-execution; `Refunded` denotes release of held funds. In one failure transaction append both transition history records and release the hold; externally observable final state may be Refunded. Completed, Rejected and Refunded remain final. A late/duplicate outcome is acknowledged and logged without another financial effect. Definitive non-execution must be authoritative; a temporarily missing reference or incomplete settlement file is not evidence for release.

### Optional completed-payment refunds (FR-27)

This is distinct from mandatory failed-payment releases. Keep the original payment Completed. If implemented: separate refund request with independent status, unique request/operation ID, full-only refund, authorized support approval and confirmed biller reversal before financial posting. Reverse principal and service fee, reverse commission if agent-assisted, return funds to original payer wallet. Store gross refund and commission reversal in one atomic financial transaction; agent-funded payments return to the same agent wallet, so the reversal can be netted against the simultaneous refund without overdraft. If a system counterpart has already been settled or cannot cover the posting, require an explicit reconciliation/funding policy before enabling refunds (no negative balances, no silent write-off). Do not invent a reversal capability for mock billers that lack it; gate FR-27 on that contract. Optional daily totals FR-28 can consume/report snapshots without changing core modules.

## 6. Transaction boundaries and failure recovery

| ID | Coordinator | Operations within one PostgreSQL transaction | Outside transaction |
|---|---|---|---|
| T0 | AW | Account + wallet creation where applicable; audit and verification delivery intent | SMS delivery / identity document review |
| T1 | PAY | Claim idempotency key, validate authoritative account/catalog/pricing versions and eligible limit, reserve capacity, reserve funds, balanced journal + audit, Initiated → FundsHeld history, durable dispatch intent | Bill inquiry/network; actual biller execution |
| T1R | PAY/RISK | Persist Rejected history and key result; counted velocity attempt/block and audit as required; no hold/limit reservation | None |
| T2 | INT + PAY dispatch coordinator | Claim one execution dispatch by payment reference, durable attempt identity and state/intent transition to SentToBiller at handoff to transport | One external execution attempt; no DB locks while waiting |
| T3 | PAY | Verify outcome and state; consume hold, biller/fee postings, commission record and credit, finalize daily reservation, Completed history, financial audit and payment outcome event outbox | Notifications, RabbitMQ publish |
| T4 | PAY | Definitive failure, Failed history, release exact hold and original-day capacity, Refunded history, journal/audit, outcome outbox | Notifications |
| T5 | PAY + INT | Persist Unknown and timeout evidence, durable status query schedule (or idempotent scheduling event), history | Subsequent status queries at 1/5/15 minutes |
| T6 | AW | Idempotent simulated funding or agent transfer; balanced postings + stored balances + audit | Cash handover is outside system |
| T7 | CAT/FEE/RISK/AW | Authorized configuration/account changes + admin audit in same transaction | Cache refresh, notifications after commit |
| T8 | REC | Store settlement comparison run + discrepancy report; no money movement | Support resolution invokes T3/T4, only with authoritative evidence |
| T9 | NOT/REC | Consume event, inbox dedupe + durable local work/projection together | External delivery / report file retrieval |
| T10 (optional) | PAY | Finalize approved and biller-confirmed refund; balanced reversal postings, commission reversal record, audit, refund event | External reversal execution / notification |

One transaction coordinator passes a common PostgreSQL connection/transaction context (or equivalent shared unit of work) to participants; modules still issue only their own SQL. No nested independent commits on atomic paths. Acquire/lock resource keys in a globally consistent order; use bounded deadlock/serialization retry only for pure DB transactions. Recheck current account status, sufficient funds, limit capacity and configuration at authoritative confirmation. Preliminary balance/eligibility queries are advisory. Velocity decisions that must survive a rejection are persisted in a deliberately committed rejection/attempt path; a rolled-back hold must not erase a qualifying attempt or block. Ensure that one distinct attempt is counted once even after transaction retry. Test both successful and rejected concurrent paths.

### Idempotency and dispatch failure window

- Globally unique payment idempotency key, bound to authorized initiator and canonical request fingerprint; prevent information disclosure when another actor submits a known key. Duplicate same details returns current/original result, including Rejected; mismatched details conflict. New key is a new logical payment, not a guarantee against a person intentionally paying the same bill twice. Retain keys for lifetime of payment record (proposed review baseline).
- Use persistent unique constraints for keys, payment refs, execution claims, posting operation IDs and consumed messages. Conditional state transition/locking prevents callback, retry and support racing into two finalizations. Callback evidence is checked against biller, original reference, expected amount (if present) and authentication before applying. An Accepted outcome does not finalize or start Unknown retries; INT durably schedules the separate final-confirmation deadline and cancels/ignores it when definitive evidence arrives.
- A transactional dispatch intent is not permission to re-execute a payment. A worker claims the unique execution attempt durably before sending. `SentToBiller` is recorded at dispatch handoff; if crash happens between claim and send, actual transmission is uncertain and the recovered attempt follows Unknown/status-query recovery. Never reclaim a claimed execution for an automatic payment resubmission. Unclaimed intents can be processed normally. Mock contract must define authoritative status by original reference, distinguish pending vs definitive non-execution and never give definitive absence while an attempt can still arrive/execute. Re-query does not execute payment. Disable implicit HTTP/proxy retries on payment execution. Circuit open before admission => Rejected before hold; if outage races after reservation, follow safe dispatch/definitive non-execution or Unknown recovery, not an illegal FundsHeld → Rejected transition.
- Internal keys ensure at-most-once logical payment and internal money effects. At-most-once execution *attempt* is conservative; internal keys alone cannot prove external execution exactly once or guarantee eventual resolution after a network/crash ambiguity. Mock billers should additionally deduplicate by reference for robust end-to-end tests (proposed contract improvement), but PayLink does not depend on automatic resubmission. If evidence never becomes definitive, funds remain held, visible to support. This is an explicit limitation, not a claim of stronger guarantees.

## 7. Two-stage event evolution

Initial: direct request/response module APIs for core workflows. Shared internal event dispatcher transports committed outcome events to notification and reconciliation consumers; persistent jobs handle delays, and no external I/O occurs in financial transactions. Record a baseline commit/tag (suggested `architecture-baseline`) and tests. Initial reconciliation can use owner queries at scheduled run time and compare an immutable cutoff snapshot.

Evolved: same business contracts, same application and database; replace transport for Notifications and Reconciliation with RabbitMQ. Durable outbox written on producer commit; relay publishes with confirmation; mark sent only after confirm. Duplicates can occur, so consumer inbox/delivery IDs dedupe by event ID and subscriber. Acknowledge broker only after inbox and local work/projection commit. Transient failures use bounded retry/backoff and dead-letter handling; durable local jobs handle notifications and scheduled reconciliation. Broker down: core payment commits remain valid, outbox accumulates; recover and drain with alerts. Reconciliation consumes payment outcome events for a projection and a scheduled/settlement-ready event to trigger report; compare authoritative payment queries or use a verified complete event watermark at a defined cutoff (do not report missing projection data as a discrepancy).

Publishers define event schemas; subscribers own handlers; host/composition root registers bindings; transport infrastructure owns routing/dispatch. No broker-specific types in domain or public DTOs. No financial correctness reliance on broker delivery. Notification delivery to external providers is at-least-once attempt unless provider supports idempotency; use stable delivery identifiers where supported and dedupe inside PayLink.

## 8. Security and runtime constraints

Authenticate customer/agent/staff endpoints and derive actor from trusted identity context, not a caller-supplied arbitrary account ID. Enforce resource ownership (payer, agent, authorized beneficiary), least privilege and staff roles at public boundaries. Callback endpoints authenticate biller-specific credentials/signature, prevent replay effects, redact secrets and sensitive payloads, rate-limit public endpoints. Store secrets outside checked-in config, including ElectroCo v2 signing key, database and broker credentials. Use exact decimal values, structured correlation IDs and timestamps (UTC storage; Cairo calendar-day policy). Admin changes are versioned/audited and take effect for new confirmations; in-flight accepted financial terms remain stable. TLS and external provider authentication in deployed environments; mock-only credentials clearly distinguished.

## 9. Quality attributes and assignment traceability

See [quality and delivery](quality.md) for performance, availability, modifiability analysis, NFR tests, the eight hard cases, five pattern candidates, CI, deployment and ElectroCo v2 change acceptance. The architecture specifies mechanisms and tests; performance and coverage are not measured yet.

## 10. Parallel development plan

After team review, freeze a versioned baseline of `Contracts/`, DTO/event schemas, transaction API, configuration schema and error codes. Publish contract test fixtures/fakes for every module. Merge shared interfaces and skeleton host first; do not wait for implementations. Each owner writes module tests against fakes and own test database schema; integration tests replace fakes with real modules. Avoid concurrent edits to another owner's migrations/project. Changes to public contracts require consumer review and coordinated versioning.

| Workstream (assign according to team capacity) | Can proceed against | Owner deliverable |
|---|---|---|
| Accounts & Wallet / Audit | Money and transaction contracts | Ledger invariants, funding, identity, audit tests |
| Payment / Fraud | AW, FEE, CAT, INT fakes | State orchestration, idempotency, limit admission, workflow tests |
| Integration / Catalog | Stable canonical DTOs and mock protocols | Three logical adapters, config, status queries, callbacks, v2 isolation |
| Fees & Commissions | Pricing DTO and audit fake | Strategies, versioned rules, commission tests |
| Notifications / Reconciliation | Outcome event fixtures and query fakes | Initial consumers, RabbitMQ evolution, retry/report tests |
| DevOps / quality (cross-cutting) | Host skeleton and Compose contracts | CI, coverage, integration/load tests and deployment evidence |

Workstreams are not assigned to a fixed number of teammates; balance based on complexity and team size. Review the transaction coordinator and canonical contract fixtures together, then let owners decide implementation. Integration gates: all contract tests → full PostgreSQL flow → broker evolution → ElectroCo v2 diff → performance/failure tests. Required architecture changes go through ADR review; local algorithms/pattern details do not require global redesign.

## 11. Mandatory internal constraints vs owner freedom

| Module | Mandatory constraints | Left to owner |
|---|---|---|
| AW | Balanced immutable postings, atomic projections and audit, nonnegative natural balances, distinct holds and operation IDs, no direct balance overwrite | Entity design, persistence mapping, locking implementation within shared ordering contract |
| PAY | Exact state machine; durable idempotency/dispatch; T1/T3/T4 atomicity; no external I/O inside transaction; events after commit | Orchestrator decomposition, State pattern classes, scheduling integration |
| INT | One logical adapter per biller; normalized outcomes; signing/unit conversion confined; per-biller bulkheads/circuit breakers; no ambiguous execution retry; authenticated callback; durable status jobs | Factory/adapter implementation, HTTP library, configuration mapping engine |
| CAT | Typed dynamic schemas; active/service bounds; stable IDs; generic config onboarding | Validation schema format/editor, internal storage design |
| FEE | Config-driven fixed/percentage/tier/promotion; exact decimal; accepted quote version; commission credited atomically | Strategy implementation, promotion rule representation |
| RISK | Consistent atomic admission with balance; no duplicate velocity effects; distinct manual/automatic blocks | Counter structures, chain of rules, implementation |
| NOT | Nonblocking external delivery; persistent retry state; dedupe per channel; no changes to payment | Template/provider strategy, backoff implementation |
| REC | Nightly durable runs, complete-cutoff comparison, reports only, safe replay | Comparison algorithm, projection design, scheduling |
| AUD | Append-only, explicit actor/parties/amount/purpose, transactional recording | Storage schema, query/index implementation |

Team must confirm configuration and edge details before writing their associated acceptance tests: callback confirmation deadline (required configurable value; no hard-coded default mandated); quote lifetime, OTP expiry/attempts, rounding mode, notification retry delay, velocity definition for early invalid/blocked requests, mock status finality and benchmark mix. Suggested default semantics: only authorized distinct valid confirmations reaching eligibility evaluation count as qualifying attempts; malformed/unauthorized/conflicting/duplicate requests and already-blocked requests do not count; retain idempotency keys while payment exists. These are explicit proposed owner-level policies, not source facts. Contract freeze need not wait on numeric timeout values if supplied through configuration and documented tests. FR-27 reversal protocol and settled-counterpart funding must be clarified before implementing optional feature.

## 12. Phase 1 artifact corrections (not edits to original files)

| Original | Required alignment |
|---|---|
| `requirements.md` FR-17, ER/domain customer relation | Agent wallet charged; beneficiary account nullable; require contact and biller identifier; actor and payer explicit. A registered customer can also use an agent. |
| `database-er.puml` account/wallet mandatory 1:1 | Only wallet-owning roles; identity role/credential/verification missing. |
| ER `ledger_entry` (wallet, amount, reason) | Journal transaction, debit/credit postings, counterpart accounts, hold IDs, explicit audit parties; balances projections. |
| ER `biller.protocol`, single service field | Catalog services/dynamic schemas separated from integration protocol configuration. |
| ER `payment` (amount/fee/status) | Snapshot total, service, beneficiary inputs/contact, actor/optional customer, idempotency fingerprint, versions; durable dispatch intent. |
| `pay-bill-sequence.puml` | Login separated from inquiry; Catalog and RISK own policies; atomic admission and completion, asynchronous receipt, accepted TopUpNet path. |
| `refund-sequence.puml` | Failed and Refunded recorded with release in same transaction; notification after commit. |
| `payment-state.puml` | Preserve all states and transitions; support-authorized settlement evidence, accepted callback deadline and dispatch ambiguity annotations. |
| FR-4/FR-5 | Agent transfer and simulated agent funding; ledger-derived stored balances, not independently overwritten. |
| FR-26 / FR-13 | Report-only reconciliation; support authorizes Unknown resolution with evidence; terminal contradictions flagged. |
| FR-27 | Optional separate lifecycle, not a Completed → Refunded payment transition. |
| Use-case diagram | Add missing registration, top-up, support/reconciliation, notification/administration use cases as appropriate; current source covers FR-15–21 subset. |

Original Phase 1 diagrams are reference inputs. The new architecture diagrams are not a replacement for detailed domain/ER designs; respective owners revise those in review. See [ADRs](../adr/README.md) for decision rationale.
