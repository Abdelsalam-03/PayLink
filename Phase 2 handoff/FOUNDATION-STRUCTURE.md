# PayLink — .NET foundation structure

**Purpose:** input to Codex for a restructuring PR, not a replacement architecture or a business implementation. .NET 10 / ASP.NET Core / PostgreSQL 17. Preserve the existing repository, names where practical, Phase 1 documentation, pipeline and health route. The actual repo has not been inspected here: the layout below is proposed; adapt paths in the plan after inspecting the existing solution and project references.

## Source locations

The team placed the extracted architecture package in a root-level `architecture/` directory, with `OVERVIEW.md` next to its `docs/`. The detailed sources are therefore `architecture/docs/architecture/{README.md,contracts.md,communication.md,quality.md,diagrams/}` and `architecture/docs/adr/`. Confirm actual paths. Read existing requirements, Phase 1 diagrams, instructor brief (if stored in repo or attached to Codex), `WORK-DISTRIBUTION.md`, and `CONTRACT-MANIFEST.md`. Course requirements take precedence; flag conflicts rather than inventing new semantics.

## Target tree

```text
PayLink/
├── PayLink.sln or PayLink.slnx       # retain existing solution format/name
├── Directory.Build.props            # common net10.0, nullable, implicit usings, etc.
├── Directory.Packages.props         # only if central package management is adopted
├── AGENTS.md                        # repository-wide architecture guidance
├── src/
│   ├── PayLink.Api/                  # existing host; do not rename needlessly
│   │   ├── Program.cs               # composition root only
│   │   ├── Composition/             # module registration and event wiring
│   │   ├── Configuration/           # shared settings validation
│   │   ├── Middleware/               # correlation/errors/auth integration
│   │   └── Endpoints/               # health and cross-module support history only
│   ├── BuildingBlocks/
│   │   ├── PayLink.BuildingBlocks.Contracts/
│   │   │   ├── Common/              # Money, ServiceKey, BillInputs, Beneficiary, etc.
│   │   │   ├── Identity/            # ActorContext, role, IActorContext
│   │   │   ├── Transactions/        # ITransactionCoordinator, ITransactionContext
│   │   │   ├── Events/              # envelope, publisher, handler abstractions
│   │   │   ├── Jobs/                # job scheduler, job envelope/handler abstractions
│   │   │   └── Time/                # IClock
│   │   └── PayLink.BuildingBlocks.Infrastructure/
│   │       ├── Persistence/         # connection/transaction coordination, migration runner
│   │       ├── Events/              # outbox/inbox, in-process dispatcher, worker ports
│   │       ├── Jobs/                # durable scheduler and claim/lease machinery
│   │       ├── Identity/            # host actor-context adapter
│   │       ├── Time/                # system clock
│   │       └── Migrations/          # shared technical tables only
│   └── Modules/
│       ├── AccountsWallet/
│       ├── Audit/
│       ├── Payments/
│       ├── Fraud/
│       ├── Catalog/
│       ├── Integration/
│       ├── Fees/
│       ├── Notifications/
│       └── Reconciliation/
├── tests/
│   ├── PayLink.Testing/              # test-only contract fakes, fixtures, clock
│   ├── Modules/                     # one test project per business module
│   ├── PayLink.Architecture.Tests/  # allowed project refs, contract dependency checks
│   ├── PayLink.Integration.Tests/   # real PostgreSQL/API/shared infrastructure
│   └── Performance/                # workload harness, later implemented
├── mocks/                           # ElectroCo, AquaCo, TopUpNet, NotificationProvider
├── architecture/                    # existing extracted architecture package
├── docs/                            # existing course documents, design, prompt log
├── Dockerfile                       # adapt existing path/build context
├── compose.yaml                     # retain existing compose filename if different
└── .github/workflows/               # adapt existing workflows, not replace blindly
```

For every module `X`, create **one C# class-library project**. Contracts and implementation live together; folders are not additional projects.

```text
src/Modules/X/
├── PayLink.X.csproj
├── Contracts/                     # namespace PayLink.X.Contracts
│   ├── Interfaces/               # public module APIs
│   ├── Commands/
│   ├── Queries/
│   ├── DTOs/
│   └── Events/                   # producer-owned public events
├── ModuleRegistration.cs         # public host registration entry point
├── Presentation/                  # endpoints and HTTP models
├── Application/                   # use cases, handlers, private ports
├── Domain/                        # entities and business rules
└── Infrastructure/                # repositories, adapters, migrations
```

Use `.gitkeep` only where an empty directory needs tracking. Do not generate business classes or business migration DDL. Each owner designs internals. This creates **9 business projects**, 2 shared technical projects and 1 host (12 production projects before tests and mock applications). Do not create separate module contract, domain, application or infrastructure `.csproj` files. Keep existing equivalent paths where practical.

### Visibility and layers

- Declare interfaces, command/query records, DTOs and events intended for other modules `public`, in `PayLink.X.Contracts` or its subnamespaces.
- Declare module implementation classes, domain entities, repositories, internal interfaces and handlers `internal` wherever possible. The module's public registration entry point wires concrete types into dependency injection. It is for the host only.
- Prefer internal endpoint handlers. If MVC controller discovery or a framework requires a public type, document that exception and prohibit other modules from consuming it. Minimal API registration can avoid exposing controller types.
- Contract methods may expose only public contract types, never private domain entities, ORM types or implementation classes.
- Modules reference other **module projects** and consume their public contracts only. The compiler prevents direct access to internal types, but folders and namespaces do not enforce layer rules; public framework exceptions and namespace usage need review and lightweight architecture tests. Do not use `InternalsVisibleTo` between business modules; narrowly scoped test assemblies may use it.

## Project references

`A -> B` means project `PayLink.A` may reference project `PayLink.B`, but its business code may consume only B's `Contracts/` types. All modules may reference BuildingBlocks.Contracts; use BuildingBlocks.Infrastructure only where needed for technical integration, not in domain or contract code. Add only references actually needed.

| Project | Other module projects allowed |
|---|---|
| AccountsWallet | Audit |
| Audit | none |
| Payments | AccountsWallet, Catalog, Integration, Fees, Fraud, Audit |
| Fraud | AccountsWallet, Audit |
| Catalog | Integration, Audit |
| Integration | Audit |
| Fees | Audit |
| Notifications | AccountsWallet (verification/contact), Payments (outcome events) |
| Reconciliation | Integration, Payments, Audit |

Example: `PayLink.Payments.csproj` references `PayLink.AccountsWallet.csproj`; payment code imports `PayLink.AccountsWallet.Contracts` (or its subnamespaces) and uses `IWalletApi`. It must not consume `PayLink.AccountsWallet.Domain`, `Application`, `Infrastructure` or `Presentation` types.

Shared contracts depend on BCL only. Public module contract types use common values or other producer-owned public contract types within the allowed dependency graph (e.g. Payments uses Integration's OutcomeEvidence). Do not create a reverse PAY/REC or PAY/INT dependency; host composes cross-module history and event wiring. NOT consumes AW/PAY events, never provider internals. INT emits its own evidence event and does not import PAY. Common validated bill inputs remain neutral, so INT does not need a CAT reference. The host references module projects to invoke registration and compose dependencies; no business rules in host. Shared infrastructure references shared contracts, not business modules. Module tests may access their own internal types via narrowly scoped test visibility. Check direct project references, cycles, public surface and forbidden cross-module namespace/type dependencies, including transitive references; keep checks simple and do not introduce a framework solely for architecture tests.

## Shared contracts and infrastructure

The following are cross-cutting technical facilities. They are not the property of any one business module. The lead owns the foundation PR and subsequent changes require review; Part 4 owns the later RabbitMQ transport, not the whole transaction or scheduling platform.

| Facility | Foundation implementation / contract | Owner boundaries |
|---|---|---|
| Common DTOs | Exact decimal Money; IDs, service keys, typed inputs, actor, result, errors, pagination, UTC and event envelope. See manifest. | No module domain entities or private models. |
| Transaction coordination | `ITransactionCoordinator`, `ITransactionContext`; concrete PostgreSQL coordinator using one connection and transaction across participants. Explicit participation and no nested commits. | PAY/AW coordinate business transactions; module repositories use their own tables. |
| DB access bridge | Provider-specific adapter to access shared transaction connection and transaction from Infrastructure only. Use one Npgsql-based connection/transaction or equivalent EF Core shared enlistment; select after repo inspection. | Public contracts never expose Npgsql/EF types. No global shared business DbContext. |
| Clock and actor context | IClock and test clock; authenticated IActorContext and correlation middleware; system actor/original actor distinction for background work. | AW owns auth decisions; shared context does not implement login or authorization business policy. |
| Event publication | IEventPublisher.EnqueueAsync writes outbox using caller transaction; generic event serialization and version registry. | Producer module owns payload, not shared infra. |
| Event consumption | IEventHandler<T>; initial durable in-process dispatcher, inbox dedupe by consumer+EventId, commit local effects before acknowledging. | Consumers own handlers and local intent/projection. Part 4 adds RabbitMQ adapter after baseline. |
| Durable jobs | IJobScheduler, job descriptor/handler, persistence and safe claims/leases, cancellation/dedupe. | Module owns job payload/retry policies; execution dispatch is **not** a normal retryable job and never reclaimed after ambiguous claim. |
| Migrations | Shared technical migrations + per-module migration registration; deterministic order and separate ownership/history. | No cross-module DDL/SQL from business modules. |
| API conventions | DI composition, HTTP error mapping, OpenAPI, health/live and ready, actor context, configuration validation. | Each module implements its own endpoints. No fake successful business endpoints. |
| Testing | Test-only fakes (explicitly configured responses), fixture builders, fake clock, transaction/event probes, PostgreSQL integration harness. | Do not register test fakes in production. |

### Minimum working shared infrastructure acceptance

- Real PostgreSQL test demonstrates two distinct participant writes commit together or roll back together on a failure, including an outbox insert. Use test-owned tables, not invented production business tables.
- No network call or message publication inside transaction; after-commit dispatcher publishes only durable committed events. Duplicate consumption cannot commit a second local effect. A failed handler leaves a recoverable message.
- Initial transport is in-process, backed by durable outbox/inbox; background worker can recover pending work on restart. Jobs persist due time/key and are bounded, with configurable test time. Do not route payment execution through a generic retry handler.
- `IActorContext` is derived from authentication; system jobs use explicitly propagated actor/correlation metadata. Never trust actor role from HTTP body. Shared technical infrastructure stores no plaintext passwords/OTP in events.
- Host builds, health works, unimplemented business modules are not registered as fake services, and only completed endpoints are advertised as functional. Module registration hooks compile even before business implementation.

If implementing all common infrastructure in one PR is too large, split into foundation A (module projects, public contracts, visibility rules and test fixtures), and foundation B (working shared PostgreSQL transaction + initial durable events/jobs). Merge A to unblock module design; establish B before any cross-module integration claims. The lead coordinates B and Part 4 assists with generic event/job tests. Do not push the implementation of transaction coordination or generic event persistence onto an arbitrary business owner after the freeze.

## Transaction contract obligations

Use the baseline IDs from architecture README §6. Transaction-bound commands receive an explicit context, never create their own transaction. T0 registration, T1 admission/hold, T1R durable rejection, T2 unique dispatch claim+handoff, T3 completion/capture+commission, T4 failed/release, T5 Unknown+scheduling, T6 funding, T7 admin audit, T8 report, T9 inbox+local effect, optional T10 reversal. Only the coordinator commits. Retry whole pure DB unit only for recognized transient concurrency failures; no retry external execution. Consistent lock ordering and authoritative recheck are mandatory, but business owners select concrete lock strategy with integration tests.

## Configuration and ownership

Common options for connection strings, schema migration mode, logging/health, event transport mode and worker controls. Module owners add own options: fee/limit/rounding, biller wire config, callback deadlines, retry schedules, delivery providers. Required but unspecified values (quote expiry, callback final deadline, percentage rounding, mock wire schema/signing) must be explicitly recorded, not made-up instructor facts. Environment secrets outside repository. Initial Compose must not require RabbitMQ; evolved overlay/profile or separate compose file may be added by Part 4. Existing mock services if any must be preserved; do not create functioning fake billers in foundation.

## What Codex must not implement

No domain model or business repository design, no payment orchestrator, no ledger algorithms, no authentication credential storage implementation, no limit/fee engine, no biller adapters, no actual notification/reconciliation handlers. No fake business-success endpoints. No change to original requirements or approved state machine. No new business module or cross-module contract cycle. Keep optional completed-payment refund and daily totals as reserved extension contracts, not enabled endpoints.

## Verification and handoff

- Inspect and preserve existing build and tests before moving files; report pre-existing failures. Maintain host startup/health and Docker build context. Use existing solution naming and CI tooling unless change is needed.
- Build/test the full solution, run architecture reference checks, PostgreSQL tests where environment permits, Docker/Compose checks if available. Record exact commands, actual exit results and blockers. Do not claim tests that were not run.
- Keep all changes in `chore/architecture-foundation`; no merge/push without team workflow. Deliver tree, dependency graph, generated interface/DTO list, decision log, migration ownership, shared infrastructure test results and list of remaining module-owner work.
