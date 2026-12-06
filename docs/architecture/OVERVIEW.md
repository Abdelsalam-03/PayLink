# PayLink — Architecture Overview

This is the proposed architecture for Phase 2. Read this file first, then use the reading order at the end to review the detailed design before we agree on it as a team.

## 1. Architectural approach

PayLink is a **Layered Modular Monolith** built with C#, ASP.NET Core Web API (.NET 10), and PostgreSQL 17. It runs as one application, divided into independent business modules with explicit public contracts and exclusive ownership of their data.

We chose a modular monolith so that we can work on separate modules without managing multiple services or distributed transactions. Using one database lets us commit related financial changes in a single transaction. Later, we will introduce RabbitMQ for Notifications and Reconciliation to meet the assignment’s architecture evolution requirement.

## 2. Module decomposition

| Module | Responsibility and owned data |
| --- | --- |
| **Accounts & Wallet** | Accounts, authentication, verification, wallets, double-entry ledger, balances, fund holds, top-ups and financial postings. |
| **Biller Catalog** | Billers, services, availability, required input fields and service amount bounds. |
| **Payment Processing** | Inquiry and payment orchestration, idempotency, payment lifecycle, history and optional completed-payment refund requests. |
| **Biller Integration** | External adapters, protocol and data mappings, payment execution, callbacks, status re-queries, settlement acquisition and fault isolation. |
| **Fees & Commissions** | Fee rules, promotions, commission calculations and commission records. |
| **Fraud Checks** | Payment eligibility, transaction limits, velocity checks, capacity reservations and account blocks. |
| **Notifications** | SMS, email and push channels, templates, delivery state and retry handling. |
| **Reconciliation** | Nightly settlement comparisons, discrepancy reports, support review and optional daily summaries. |
| **Audit** | Immutable records of financial movements and administrative actions. |

Payment Processing coordinates the central workflow but does not implement the other modules' business rules. Fees & Commissions calculates and records commission; Accounts & Wallet performs the actual financial posting. Reconciliation reports differences but cannot directly edit payments or balances.

See [module decomposition](docs/architecture/diagrams/03-modules.puml) for the complete dependency graph.

## 3. Layers and module boundaries

Each module follows a consistent set of architectural responsibilities:

| Layer or boundary | Responsibility |
| --- | --- |
| Presentation | REST endpoints, request validation and callback entry points. |
| Public contracts | Operations, DTOs and events available to other modules. |
| Application | Use cases, orchestration, authorization and transaction coordination. |
| Domain | Business entities, rules and invariants, independent of infrastructure. |
| Infrastructure | Database access, external adapters, jobs and messaging implementations. |

Public contracts are a module boundary, not necessarily a separate runtime layer. Other modules may use those contracts but must not access private entities, repositories, controllers or database tables. The application host wires dependencies together; shared infrastructure provides technical abstractions, not business rules.

Although modules share one physical PostgreSQL database, each owns its logical schema, writes its own data and manages its migrations. Cross-module access occurs through public interfaces or approved projections.

See [layered architecture](docs/architecture/diagrams/04-layers.puml) and [public contracts](docs/architecture/contracts.md).

## 4. How a payment works

```mermaid
flowchart TD
    A[Bill inquiry: Catalog, Integration, Fees] --> B[Show amount, fee and total]
    B --> C[Customer or agent confirms with idempotency key]
    C --> D[Atomic admission: validate, reserve limits and hold funds]
    D -->|Rejected| R[No hold or biller execution]
    D -->|Committed| E[Durably claim dispatch and contact biller]
    E -->|Confirmed| F[Atomic completion: charge, fee, commission, audit]
    E -->|Definitive failure| G[Atomic failure and release: Failed then Refunded]
    E -->|Accepted or uncertain| H[Await callback or enter Unknown at deadline]
    H -->|Authoritative success| F
    H -->|Authoritative non-execution| G
    H -->|Unresolved| I[Keep funds held; re-query and reconciliation]
    I -->|Authoritative success| F
    I -->|Definitive non-execution| G
    F --> J[Publish committed outcome for notifications and reconciliation]
    G --> J
```

For the exact state transitions, see [the payment state diagram](docs/architecture/diagrams/13-payment-state.puml). A bill inquiry does not create a payment or move money. If the fee or total changes before confirmation, the customer must confirm the updated amount. For agent-assisted payments, the agent's wallet and limits apply; the beneficiary need not have a PayLink account, but a biller identifier and mobile number are required.

## 5. Financial correctness and transaction boundaries

The ledger is the source of truth. Stored balances are projections updated atomically with balanced, immutable postings. All amounts use exact decimal arithmetic. Available, held and system account balances must remain non-negative under their defined accounting conventions.

The key financial operations use **shared PostgreSQL transactions** across participating modules:

| Operation | What must commit together |
| --- | --- |
| Payment admission | Idempotency claim, eligibility and limit reservation, fund hold, ledger and audit entries, payment state and dispatch intent. |
| Payment completion | Capture held funds, biller and fee postings, applicable commission credit, limit finalization, payment state, audit and outcome event. |
| Definitive failure | Release hold and limit capacity, ledger and audit entries, Failed → Refunded history and outcome event. |
| Wallet funding or top-up | Balanced postings, updated balance projections and audit. |

Each module still writes only its own data, using a common transaction context. Preliminary balance or eligibility checks are not sufficient: the authoritative checks must be concurrency-safe at reservation time. Rejection records and fraud blocks must be saved even when a reservation fails.

**No external network call or broker publish may be performed inside a financial database transaction.** Notifications are independent of payment success. See the [transaction boundary specification](docs/architecture/README.md#6-transaction-boundaries-and-failure-recovery).

### Duplicate requests and uncertain outcomes

Persistent idempotency keys, unique execution claims and idempotent ledger postings prevent duplicate internal effects. A repeated key returns the original/current result; conflicting request details are rejected. A new key represents a new logical payment.

Live biller requests have a 10-second initial timeout. TopUpNet may acknowledge acceptance and confirm later, using a separate configurable callback deadline. An Unknown payment retains its hold; status re-queries at 1, 5 and 15 minutes use the original reference, never resubmit execution. Support may resolve Unknown through Payment Processing only with authoritative evidence. Completed, Rejected and Refunded are final states.

Internal keys alone cannot guarantee exactly-once external execution across a network failure or crash. We do not resend a payment if we cannot determine whether the biller received it. This may leave the payment unresolved until reliable evidence arrives.

Mandatory failed-payment fund release is distinct from the optional FR-27 refund of a completed payment. If we implement FR-27, it will have its own lifecycle. Support approval and confirmed biller reversal are required before returning the full amount and fee to the original payer and reversing any agent commission atomically.

## 6. Communication and architecture evolution

Direct request/response contracts are used when a module needs another module's result to continue, especially for financial operations. These may use asynchronous C# I/O (`Task<T>`) without changing the required business ordering. External biller and notification I/O must be non-blocking and isolated from critical transactions.

Events are used for deferred reactions and outcomes. Publishers define public event schemas; subscribers own their handlers; shared infrastructure handles registration, routing and delivery.

```mermaid
flowchart LR
    subgraph S1[Stage 1 - Modular monolith]
        P1[Committed business events] --> E1[In-process dispatcher]
        E1 --> N1[Notifications]
        E1 --> R1[Reconciliation]
    end
    subgraph S2[Stage 2 - Event-driven evolution]
        P2[Committed business events] --> O2[Outbox relay]
        O2 --> M2[RabbitMQ]
        M2 --> N2[Notifications inbox]
        M2 --> R2[Reconciliation inbox]
    end
```

In both stages, the core financial operations stay in the monolith and use the same PostgreSQL transaction rules. Persisted jobs and transactional outbox records protect committed work from process crashes; in the evolved stage, inbox deduplication protects consumers from repeated broker deliveries. Broker or notification-provider outages must not roll back committed payments. Keep the initial version in Git so we can demonstrate the architecture evolution.

## 7. Extensibility and quality targets

ElectroCo (REST/JSON), AquaCo (SOAP-style XML) and TopUpNet (asynchronous callbacks) each have a logical adapter behind the same normalized contract. Compatible billers may reuse configurable protocol components; new behavior is implemented inside Biller Integration. NetCo CSV batch integration is optional and excluded from the initial scope.

The mandatory ElectroCo v2 change (renamed fields, pounds-to-piasters conversion and signed requests) must affect only its production integration/configuration, not core modules. Each biller has independent timeout and fault-isolation mechanisms.

| Quality attribute | Design target |
| --- | --- |
| Correctness | No duplicate internal charges or negative balances in concurrency tests. |
| Performance | At least 100 completed financial payments/second for 60 consecutive seconds, excluding notification delivery. |
| Resilience | Zero failures of valid healthy-biller payments attributable to another biller's outage. |
| Modifiability | New biller support changes only Integration and permitted configuration. |
| Auditability | Every money movement has an immutable record of actor, sender, receiver, timestamp and purpose. |
| Testability | At least 70% domain line coverage in CI; target above 70% for the final submission. |

We also need at least 20 documented REST endpoints, five design patterns, automated tests for the eight hard cases, Docker Compose and CI/CD. We will verify these quality targets during implementation. See [quality and delivery](docs/architecture/quality.md).

## 8. Team review and development freedom

We need to agree on module responsibilities, public contracts, dependencies, data ownership and transaction boundaries before splitting the work. Each member is then free to design their module’s internal classes, patterns, algorithms, persistence mappings and tests within those rules.

Before we start implementing modules, we will add the agreed interfaces, DTOs, event and transaction abstractions, and test doubles to the project. If a public contract needs to change later, discuss it with the members who use it. The architecture also lists the Phase 1 diagrams and requirements that need updating.

The [architecture baseline](docs/architecture/README.md#1-source-and-decision-precedence) separates the decisions made during requirements clarification from the technical choices we still need to review together. We also need to settle a few configuration and implementation details: the callback deadline, quote and OTP expiry, monetary rounding, notification retry intervals, when a mock biller’s status is definitive, the benchmark workload, and the optional refund reversal contract.

### Recommended reading order

After reading this overview, review the following files in order. Open the `.puml` files with a PlantUML previewer.

| Step | Files | What to focus on |
| --- | --- | --- |
| 1 | [README.md](docs/architecture/README.md) | Detailed architecture: responsibilities, ownership, transactions and constraints. |
| 2 | [03-modules.puml](docs/architecture/diagrams/03-modules.puml) | Which modules exist and which public contracts they depend on. |
| 3 | [01-context.puml](docs/architecture/diagrams/01-context.puml), [02-containers.puml](docs/architecture/diagrams/02-containers.puml) | System boundaries, external actors, services and runtime containers. |
| 4 | [04-layers.puml](docs/architecture/diagrams/04-layers.puml) | Internal layers and permitted dependency directions. |
| 5 | [10-payment-flow.puml](docs/architecture/diagrams/10-payment-flow.puml), [13-payment-state.puml](docs/architecture/diagrams/13-payment-state.puml), [11-release-flow.puml](docs/architecture/diagrams/11-release-flow.puml), [12-reconciliation-flow.puml](docs/architecture/diagrams/12-reconciliation-flow.puml) | How payments progress, how money is protected on failure and how reconciliation works. |
| 6 | [contracts.md](docs/architecture/contracts.md), [communication.md](docs/architecture/communication.md) | Public interfaces, DTOs, events, interaction semantics and external API operations. |
| 7 | [07-payment-components.puml](docs/architecture/diagrams/07-payment-components.puml), [08-ledger-components.puml](docs/architecture/diagrams/08-ledger-components.puml), [09-integration-components.puml](docs/architecture/diagrams/09-integration-components.puml) | Architecturally significant internal constraints, not prescribed detailed class designs. |
| 8 | [05-initial.puml](docs/architecture/diagrams/05-initial.puml), [06-evolved.puml](docs/architecture/diagrams/06-evolved.puml), [14-deployment.puml](docs/architecture/diagrams/14-deployment.puml) | Initial deployment, event-driven evolution and runtime infrastructure. |
| 9 | [ADR index](docs/adr/README.md) and its ten linked ADRs | Why the decisions were made, alternatives and trade-offs. |
| 10 | [quality.md](docs/architecture/quality.md) | NFRs, hard-case tests, ElectroCo v2, design-pattern evidence and delivery requirements. |

Everyone should review the shared rules, financial workflows, contracts and ADRs before approving the architecture. We can revisit module-specific component diagrams in more detail once the work is assigned.

### Review questions

- Are responsibilities and dependency directions clear and appropriately separated?
- Can every module be designed and tested independently against the proposed contracts?
- Do transaction boundaries, idempotency and failure recovery protect financial correctness?
- Do the two architectural stages and integration boundary satisfy the assignment?
- Is any proposed infrastructure unnecessarily complex, or is any essential requirement missing?

If you disagree with a decision or notice a missing requirement, leave a comment on the architecture pull request so we can discuss it before restructuring the project and splitting the work.
