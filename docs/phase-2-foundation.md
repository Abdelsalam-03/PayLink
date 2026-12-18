# PayLink Phase 2 foundation

The `chore/architecture-foundation` branch gives the four work packages a shared .NET 10 solution and PostgreSQL 17 runtime. Use the original architecture for business semantics and the handoff inventory for contract review. The architecture is stored at `docs/architecture` in this checkout. [Architecture baseline](architecture/docs/architecture/README.md) · [Phase 2 work distribution](../Phase%202%20handoff/WORK-DISTRIBUTION.md)

## Repository map

```text
PayLink.slnx
src/
  PayLink.Api/                         API host and composition root
  BuildingBlocks/
    PayLink.BuildingBlocks.Contracts/  Shared value types and technical ports
    PayLink.BuildingBlocks.Infrastructure/ PostgreSQL, durable work and migrations
  Modules/
    AccountsWallet/  Audit/  Payments/  Fraud/  Catalog/
    Integration/     Fees/   Notifications/    Reconciliation/
tests/
  PayLink.Tests/                       Existing host smoke unit test
  PayLink.Testing/                     Explicit contract fakes, fixtures and test clock
  PayLink.Architecture.Tests/          Project graph and binary boundary checks
  PayLink.Integration.Tests/           PostgreSQL technical test harness
  Modules/                            One test project per module owner
  Performance/                        Reserved for the workload harness
mocks/                                Reserved provider projects
docs/                                 Phase 1 material and architecture sources
```

Each module has one class-library project with `Contracts`, `Presentation`, `Application`, `Domain` and `Infrastructure` folders. The host retains `src/PayLink.Api`, `PayLink.slnx`, the legacy health endpoint and the existing CI and Compose entry points.

## Module references and public interfaces

Modules use shared contracts. Add shared infrastructure references when a repository or module registration needs implementation APIs. Modules import contracts from their directly referenced producer projects. The table lists permitted module dependencies. The current project graph contains Payments → AccountsWallet and Integration, Fraud → AccountsWallet, and Notifications → AccountsWallet. The remaining dependencies become relevant when owners implement their modules. The 72 core operations include internal callback, verification-intent and comparison ports.

| Module | Permitted producer modules | Public APIs and main DTO families |
| --- | --- | --- |
| AccountsWallet | Audit | `IAccountsApi`, `IWalletApi` — mobile verification, account and wallet queries, identity upgrade, funding, holds and movements |
| Audit | — | `IAuditApi` — financial, administrative, security and lifecycle records and history |
| Payments | AccountsWallet, Catalog, Integration, Fees, Fraud, Audit | `IPaymentsApi`, `IPaymentOutcomeHandler` — inquiry, quote, confirmation, history, settlement view, evidence and Unknown resolution |
| Fraud | AccountsWallet, Audit | `IFraudApi` — eligibility, reservation, daily capacity, block and limit policy |
| Catalog | Integration, Audit | `IBillerCatalogApi` — billers, services, input schema, validation and availability |
| Integration | Audit | `IBillerIntegrationApi`, `IBillerExecutionApi` — capabilities, inquiry, unique execution claim, canonical evidence, status queries and settlement |
| Fees | Audit | `IFeesApi`, `ICommissionsApi` — quotes, pricing versions, rule/promotion administration and commission |
| Notifications | AccountsWallet, Payments | `INotificationsApi` — delivery status and internal verification intent |
| Reconciliation | Integration, Payments, Audit | `IReconciliationApi` — reports, discrepancies, review and internal comparison |

AccountsWallet owns `VerificationRequestedV1`. Integration owns `BillerOutcomeObservedV1` and `SettlementReadyV1`. Payments owns `PaymentHeldV1`, `PaymentUnknownV1` and `PaymentOutcomeV1`. The shared scheduler contract includes `NightlyRunDueV1`. The host registers these payload types with the event record name and schema version 1. Module owners attach consumers with stable consumer IDs as they implement local effects.

The Catalog and Reconciliation APIs include list operations described by the external API table. Callback presentation owns the raw request and converts an authenticated request to canonical evidence before invoking its internal port. Notification and reconciliation event consumption belongs to the owning applications. FR-27 completed-payment refunds and FR-28 daily summaries are deferred. Core release of funds after definitive failure remains in the contract set. [Operation manifest](../Phase%202%20handoff/CONTRACT-MANIFEST.md) · [Original API and communication table](architecture/docs/architecture/communication.md)

## Shared runtime

- The transaction coordinator opens one Npgsql connection and PostgreSQL Read Committed transaction for an explicit unit of work. A successful business decision uses `TransactionDecision<T>.Commit`. Return `Rollback` for a rejection that must discard writes. Exceptions and cancellation roll back. Module repositories create parameterized commands with `PostgresCommandFactory` and target their own schemas. Nested coordination is rejected. Business owners choose lock ordering and any safe retry policy for pure database work.
- Producers enqueue durable events inside the transaction. The initial worker uses PostgreSQL claims and a fenced lease, then invokes local consumers through the in-process dispatcher. Each consumer commits its inbox record with local effects and uses stable IDs for deduplication. Failed work follows the configured retry bounds, with exhausted work retained for inspection.
- Use the generic scheduler for retryable, idempotent work. Schedule and cancel by stable job key. Handlers receive persisted actor metadata. Payment transmission uses Integration's unique claim and post-commit dispatch seam. It requires evidence recovery after an ambiguous external attempt.
- Shared DDL belongs to `paylink_technical`. Module owners register versioned migrations with stable owner IDs and separate schemas through `AddPayLinkMigration`. Keep applied versions immutable.
- The HTTP actor adapter reads authenticated account and role claims supplied by the eventual authentication scheme. The API supplies correlation metadata, health endpoints and Problem Details. Part 1 owns credential handling and authentication configuration.

## Run and verify

```bash
dotnet restore PayLink.slnx
dotnet build PayLink.slnx --no-restore
dotnet test PayLink.slnx --no-build
dotnet format PayLink.slnx --verify-no-changes --no-restore
docker compose config --quiet
docker compose up --build
```

The Compose API exposes `/health`, `/health/live` and `/health/ready` on port 8080. Readiness uses PostgreSQL. Standalone startup with no configured connection supports liveness and reports unavailable readiness. Set `ConnectionStrings__DefaultConnection` to enable PostgreSQL. Worker and migration settings bind under `PayLink__Database__`, including `ApplyMigrations`, `EnableWorkers`, `PollInterval`, `LeaseDuration`, `WorkTimeout`, `OutboxMaxAttempts` and `OutboxRetryDelay`.

Protected API routes use bearer tokens issued by `/api/accounts/login`. User credentials are verified by AccountsWallet; the returned opaque token is stored as a hash and authentication checks its active, unblocked account session in PostgreSQL. Registration, login and health routes are anonymous; other routes require a valid bearer token, and endpoint/module authorization still enforces role permissions. To enable service-to-service `System` authentication, set `PayLink__Authentication__SystemBearerToken` through the deployment secret manager; there is no built-in development token. The development OpenAPI document is available at `/openapi/v1.json` and requires authentication.

Set `PAYLINK_TEST_POSTGRES` to an administrative connection on a disposable PostgreSQL 17 instance with permission to create and drop databases. The harness creates a uniquely named database per test and cleans it up. CI supplies a dedicated database service. Module test projects give owners a place to add domain and use-case tests. `PayLink.Testing` contains explicit fake responses and deterministic fixtures.

## Team decisions and remaining work

The architecture assigns the wallet debit to the agent for assisted payments. The Phase 1 FR-17 wording describes the customer as the payer. The foundation follows the Phase 2 architecture's payer/beneficiary distinction. The team still needs to settle the listed rounding, quote expiry, OTP policy, delivery retry timing, callback deadlines and mock protocols, and review the authoritative evidence definitions. The original documents reference the instructor brief. Its full text was unavailable during the restructure. [Phase 1 FR-17](requirements.md#fr-17-agent-assisted-payment-and-commission) · [Architecture business rules](architecture/docs/architecture/README.md#5-business-rules-and-payment-semantics)

Each owner implements business endpoints, private domain types, repositories, schema and handlers within the assigned modules. The remaining team deliverables include the three biller mocks, the notification provider, the ElectroCo v2 adapter change, the later RabbitMQ transport, reconciliation flows, the hard-case tests and workload measurements. Technical PostgreSQL tests establish infrastructure behavior using test-owned tables. Full financial flow evidence depends on the module implementations.
