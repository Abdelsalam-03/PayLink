# PayLink — Public contract implementation manifest

This file is a Codex handoff for turning the approved logical architecture contracts into compilable .NET interfaces, records and event payloads. It does not create a new business specification. The original contract catalog is reproduced in Appendix A to preserve all documented operations, DTO fields and guarantees. Read the source in `architecture/docs/architecture/contracts.md` as well; if it differs, flag the discrepancy. The names of interfaces, filenames and precise C# type mappings below are proposed foundation-level choices for review, not previously approved implementation decisions.

## 1. Module contract inventory

Create public contract types inside the owning module’s single C# project, under `Contracts/` (namespace `PayLink.X.Contracts` and subnamespaces). Do not create separate module contract projects. Declare exposed interfaces, DTOs and events `public`, and implementation types `internal` where possible. Use separate command/query DTOs wherever the operation has multiple arguments. Event records are defined by their producer and referenced by consumers. Do not put all module contracts in a global Shared project.

| Module project (contracts in `Contracts/`) | Interfaces to generate | DTO and event families to generate (all core operations in Appendix A) |
|---|---|---|
| `PayLink.AccountsWallet` | `IAccountsApi`, `IWalletApi` | Registration, account/verification, credentials/session, account and wallet snapshots, top-up/funding, hold/capture/release commands, commission allocation, movement view/result, verification event. |
| `PayLink.Audit` | `IAuditApi` | FinancialAuditRecord, AdministrativeAuditRecord, SecurityOrLifecycleAuditRecord, AuditId, AuditView, audit history query. |
| `PayLink.Payments` | `IPaymentsApi`, `IPaymentOutcomeHandler` (internal module-facing boundary, not HTTP) | InquiryRequest, ConfirmRequest, PaymentQuote, PaymentResult, PaymentSnapshot, PaymentSummary, PaymentHistory, SettlementPaymentView, ResolveUnknownRequest, payment query/filter DTOs; PaymentHeldV1, PaymentUnknownV1, PaymentOutcomeV1. |
| `PayLink.Fraud` | `IFraudApi` | EligibilityRequest/Result, LimitResult, LimitPolicySnapshot, BlockSnapshot, attempt/reservation/finalize/release commands and policy queries. |
| `PayLink.Catalog` | `IBillerCatalogApi` | BillerSummary, ServiceDescriptor, InputSchema, InputFieldDescriptor, upsert and availability commands, catalog validation DTOs. |
| `PayLink.Integration` | `IBillerIntegrationApi`, `IBillerExecutionApi` | IntegrationCapabilities, Availability, BillerInquiryResult, ExecutionRequest/Claim, dispatch result, OutcomeEvidence, ScheduleAck, normalized settlement import/row/page metadata, history, BillerOutcomeObservedV1, SettlementReadyV1. |
| `PayLink.Fees` | `IFeesApi`, `ICommissionsApi` | PricingQuote, fee rule and promotion input/snapshots, pricing version, CommissionRecord, commission command/query. |
| `PayLink.Notifications` | `INotificationsApi` | Verification delivery intent, DeliverySnapshot and delivery-status query. Consumes AW/PAY producer event types; do not redefine them. |
| `PayLink.Reconciliation` | `IReconciliationApi` | ReconciliationRun, DiscrepancyView, report/query/review DTOs. Consumes PAY/INT/scheduler events; do not redefine them. |

Optional FR-27/28 contracts may be isolated in `Optional/` in their owner projects or explicitly deferred; do not enable them in the host. Callback raw payload belongs to Integration Presentation, not a canonical public module DTO. Register internal event handlers in the owning module projects using the shared generic handler contract; do not force external module consumers to call subscription methods. Notification and reconciliation handler methods in the source catalog describe consumed events, not direct external entry points.

## 2. Common contract types

`PayLink.BuildingBlocks.Contracts` is limited to cross-module value/technical contracts. It should contain the following source-defined common types: `ActorContext`, `Money`, `ServiceKey`, `BillInputs`, `Beneficiary`, `OperationKey`, `Result<T>`, `PaymentStatus`, `BillerOutcome`, `Page<T>`, `UtcInstant` (or consistently named DateTimeOffset-based UTC value). It also contains event envelope metadata, scheduler metadata, transaction and actor abstractions. `ValidatedInputs` is a proposed neutral canonical value shape here to prevent CAT/INT cycles; retain schema-version and typed scalar semantics. Avoid module-defined enum copies. Producer-specific payloads stay in the Contracts folders of their respective module projects. `NightlyRunDueV1` is a scheduler/host trigger, placed in shared scheduling event contracts (technical trigger only).

Suggested C# mapping: `Guid` for UUIDs, opaque string for payment reference and keys unless already documented otherwise, `decimal` for money/rates, `DateTimeOffset` for UTC, `DateOnly` for Cairo calendar day, `IReadOnlyList<T>`/`IReadOnlyDictionary<...>` or immutable collections for transport DTOs. JSON-compatible typed scalars (e.g. a constrained value record or validated JsonElement) are acceptable for dynamic inputs; no arbitrary `object` or executable expressions. Nullable fields follow the catalog. Use exact decimals and explicit currency; never use float/double for amounts. Result codes stable across modules; internal exceptions for infrastructure failure do not substitute for business rejection. Do not invent rounding values or missing rules. All transport records should be immutable or defensively copied.

## 3. C# signature convention (proposed)

Generate actual `.cs` files from the operation tables in Appendix A. Preserve the documented logical names with an `Async` suffix for I/O methods where appropriate. Commands/queries should return `Task<Result<T>>` (or `Task<T>` for technical acknowledgement where agreed), accept `CancellationToken`, and explicitly receive the shared transaction context for C/TX operations. Use named request records instead of long primitive lists. No default interface implementations that claim success. Separate owner-specific DTOs from HTTP DTOs and private domain types. All participating commands use the same context; do not pass provider connections through public contracts.

Example skeleton of shared contracts to make the intended boundary clear. Exact names and type definitions may be adapted after repository inspection. This is illustrative C# input to Codex, not a compiled library:

```csharp
public interface ITransactionContext { }

public interface ITransactionCoordinator
{
    Task<T> ExecuteAsync<T>(
        Func<ITransactionContext, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default);
}

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public interface IActorContext
{
    ActorContext Current { get; }
}

public interface IEventPublisher
{
    Task EnqueueAsync<TEvent>(EventEnvelope<TEvent> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default);
}

public interface IEventHandler<TEvent>
{
    Task HandleAsync(EventEnvelope<TEvent> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default);
}

public interface IJobScheduler
{
    Task ScheduleAsync<TPayload>(ScheduledJob<TPayload> job,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default);
}
```

`ITransactionContext` is opaque at the contract boundary; the concrete adapter supplies the shared PostgreSQL connection and transaction in infrastructure. The coordinator needs an explicit abort/rollback convention for business rejection (e.g. outcome or explicit abort), because a normal returned `Result<T>` cannot silently be assumed to mean commit. Codex must document the convention and test rollback of partial writes. T1R is a separately committed rejection path. Event handler transaction is provided by dispatcher and wraps inbox + local durable effects; no provider I/O inside that transaction. Generic scheduler contract is for normal durable work only, not permission to replay an execution claim.

Representative module API (not exhaustive — use Appendix A for the full set):

```csharp
public interface IWalletApi
{
    Task<Result<WalletSnapshot>> GetWalletBalanceAsync(
        WalletBalanceQuery query, CancellationToken ct = default);
    Task<Result<HoldResult>> ReserveFundsAsync(
        HoldRequest request, ITransactionContext tx, CancellationToken ct = default);
    Task<Result<MovementResult>> CaptureFundsAsync(
        CaptureRequest request, ITransactionContext tx, CancellationToken ct = default);
    Task<Result<MovementResult>> ReleaseFundsAsync(
        ReleaseFundsRequest request, ITransactionContext tx, CancellationToken ct = default);
    // Generate the remaining wallet APIs from Appendix A.
}
```

For standalone module operations (e.g. TopUpCustomer), owner application service starts its own coordinator transaction when it is the transaction owner. For C/TX calls from PAY to AW/FEE/RISK/AUD/INT, the caller supplies context. A method returning `Task` is still a direct request/response operation if awaited; it is not a broker event. Use stable event envelope, producer-specific typed payload, and handler contract for asynchronous communication.

## 4. Required foundation checks before freezing signatures

- Review generated operation list against every row in Appendix A, including rows with multiple operations separated by `/` or `,`. Split them into distinct signatures. Include necessary input/result DTOs, version fields, role context, stable IDs and nullable fields. No placeholder `object`/dynamic payloads for financial contracts.
- Source communication.md exposes `GET /billers/{id}/services` and `GET /accounts/me`, but contract catalog does not name a separate service-list or current-account operation. Resolve service listing via a documented `ListServices` query and current account via GetAccount with authenticated actor, or an equivalent reviewed mapping. These are API-to-contract gaps, not permission to invent domain behavior. Other incomplete shape details (e.g. callback auth data, paging filters, settlement metadata, registration of privileged accounts) should be raised and agreed in the foundation PR.
- The initial event transport and evolved RabbitMQ transport must share the same event payloads and contracts. Verify producer ownership and actual module project references; no PAY↔INT or PAY↔REC reference cycle. Consumers use public Contracts types only; public registration is host-facing. Notification verification data uses protected references, not plaintext OTP on broker.
- Dispatch operation only accepts a newly acquired claim, not any persisted claim as replay permission. Do not put raw provider response or transport credentials into canonical evidence DTO.
- Test every module API can be faked in test projects. Generate fakes with configurable outcomes or explicit failure for unconfigured calls, never production dummy implementations. Use source-based contract tests and snapshot examples. All generated names/signatures should be reviewed by affected owners before main freeze.
- Run actual build and lightweight architecture tests in repository. Verify each module has exactly one production project and no public implementation types except documented host/framework entry points. This manifest does not claim that any C# code has been compiled.

---

## Appendix A — Original logical contract catalog

The following section is reproduced from the supplied architecture package's `docs/architecture/contracts.md`. Relative links inside the original text refer to that source location; the operative source remains the architecture package. No business rules have been changed.

## Public module contracts and DTO specifications

Logical C# contract specification for team review; not source implementation. Operations are named to enable parallel development; owners agree exact C# syntax, namespaces, serialization and mock fixtures before implementation. `Command → Result` means request/response, logically synchronous; database and network I/O should use `Task<T>` and cancellation tokens as appropriate. Transaction-bound operations join the caller's transaction and must not independently commit. Public APIs are not controllers. See `architecture/docs/architecture/README.md` and `architecture/docs/architecture/communication.md`.

### 1. Common value contracts

| DTO / type | Fields / rules |
|---|---|
| `ActorContext` | AccountId (UUID or null for system), Role/ActorType, CorrelationId; derived from authenticated context; original initiating actor retained on deferred actions. |
| `Money` | Amount decimal, Currency = EGP; nonnegative magnitude; accounting direction separate. Exact decimal wire format, agreed rounding at minor unit. |
| `ServiceKey` | BillerId UUID, ServiceId UUID; immutable logical references, never protocol names. |
| `BillInputs` | Map of schema-defined field keys to typed scalar values; schema version. Validate required fields, type, length, range and format; no arbitrary executable config. |
| `Beneficiary` | CustomerAccountId nullable for agent, MobileNumber required, BillInputs; customer account required for self-service. |
| `OperationKey` | Stable UUID/string, scoped by operation; request fingerprint + owner for mutation idempotency. |
| `Result<T>` | Value or stable error code; correlation ID; no stack traces or external error payload. Business rejections explicit rather than exceptions. |
| `PaymentStatus` | Initiated, FundsHeld, SentToBiller, Completed, Rejected, Failed, Unknown, Refunded. Exact brief states. |
| `BillerOutcome` | Confirmed, Refused (definitive non-execution), Accepted (pending), Unknown (inconclusive); evidence fields separate. |
| `Page<T>` | Items, cursor/limit, next cursor; ordering explicitly documented, no raw DB entity. |
| `UtcInstant` | UTC timestamp with offset; daily limit derives Cairo local calendar date. |

#### Common error semantics

| Error code | Meaning | External HTTP (suggested) |
|---|---|---|
| `InvalidInput` | Missing/malformed fields or invalid schema | 400 |
| `Unauthenticated` / `Forbidden` | Missing credentials / unauthorized resource or role | 401 / 403 |
| `NotFound` | Unknown resource or exact payment ref | 404 |
| `IdempotencyConflict` | Same key, different actor/payload | 409 (do not expose other actor's payment) |
| `QuoteChanged` | Current total differs; explicit reconfirmation required | 409 with updated authorized quote |
| `InsufficientFunds`, `LimitExceeded`, `AccountBlocked`, `VelocityExceeded`, `InvalidAmount`, `ServiceDisabled` | Business rejection; when payment exists return Rejected result and reference | 200 for recorded result; 422 for pre-confirmation validation |
| `BillerUnavailable` | Known unavailable before admission; no hold | 503 for inquiry / Rejected payment result for confirmation |
| `InvalidTransition` | Outcome not valid for current state | 409 internal/admin; duplicate authenticated callback normally acknowledged |
| `PendingOutcome` | SentToBiller/Unknown, funds remain held | 202 |
| `TransientInfrastructureError` | Internal temporary failure, no claim of success | 503; retry original key, not new execution |

### 2. AW — Accounts & Wallet

Two public areas under one module; only its application services may mutate ledger/wallet data. Identity returns snapshots, not entities. `Reserve`/`Capture`/`Release` are callable by authorized internal orchestrator only, never public arbitrary HTTP endpoints.

| Operation | Type | Input → output | Guarantee |
|---|---|---|---|
| `RegisterCustomer` | C | Registration(name, mobile, password) → AccountRegistration(AccountId, verification status) | Unique mobile; pending verification; T0 |
| `VerifyMobile`, `ResendCode` | C | AccountId, code (verify only) → VerificationResult | Expiry/attempt policy configured |
| `Login` | C | Credentials → AuthSession(access token, expiry, role) | Authenticated active context; privileged provisioning separate |
| `RequestVerification`, `ReviewVerification` | C | AccountId/document ref; requestId/decision/reason → VerificationResult | Authorized review, audit T7 |
| `GetAccount` | Q | AccountId → AccountSnapshot(AccountId, role, active, verification, mobile, optional push/contact refs, version) | Authorization; version suitable for authoritative checks |
| `GetWalletBalance` | Q | AccountId or WalletId → WalletSnapshot(WalletId, owner, available, held, version) | Committed projection; not a reservation |
| `GetWalletHistory` | Q | WalletId, page → Page<MovementView> | Owner-authorized immutable history |
| `TopUpCustomer` | C | OperationKey, AgentId, CustomerId, Money → TopUpResult(transactionId, new balance) | Debit agent, credit customer, T6; authorize cash agent |
| `FundAgentSimulation` | C | OperationKey, agentId, amount, authorized actor → MovementResult | Controlled mock funding; T6; no real card input |
| `ReserveFunds` | C/TX | HoldRequest(PaymentRef, WalletId, total, actor, operationKey) → HoldResult(HoldId, amount, balance) | Atomic check + hold, unique per payment |
| `CaptureFunds` | C/TX | CaptureRequest(HoldId, paymentRef, billerId, principal, fee, optional CommissionAllocation(agentWalletId, amount), actor, operationKey) → MovementResult | Exact hold total; balanced journal incl. fee/commission; once |
| `ReleaseFunds` | C/TX | HoldId, PaymentRef, failure evidence ref, operationKey, actor → MovementResult | Exact outstanding hold, once, not on ambiguous outcome |
| `GetHold` / `GetPaymentMovements` | Q | PaymentRef → HoldSnapshot / list<MovementView> | No cross-table access by PAY |
| `ReverseCompletedCharge` (optional) | C/TX | RefundRef, original transaction/ref, payer wallet, confirmed reversal evidence, operationKey → MovementResult | Full gross refund + commission reversal; no overdraft |

`MovementView`: transaction ID, movement ID, optional payment ref, sender/receiver references, exact amount, purpose, time, actor, resulting status. `MovementResult`: operation ID, transaction ID, affected wallet snapshots; no raw posting objects. On reserve/capture/release duplicates, return original movement result or explicit conflict; cannot post again.

### 3. CAT — Biller Catalog

| Operation | Type | Input → output | Guarantee |
|---|---|---|---|
| `ListBillers` | Q | ActiveOnly, page → Page<BillerSummary> | Generic catalog; no hard-coded biller cases |
| `GetService` | Q | ServiceKey → ServiceDescriptor | Biller/name/service, active flags, min/max, schema version, catalog version |
| `GetInputSchema` | Q | ServiceKey → InputSchema | Fields defined as key, label, type, required, constraints |
| `ValidateInputs` | Q | ServiceKey, BillInputs, schemaVersion → ValidatedInputs or errors | Normalize/validate values, no provider format |
| `UpsertBiller` / `UpsertService` | C | Actor, logical IDs, display fields, bounds, active status, expected version → Descriptor | Authorized admin, audit T7; verify compatible registered integration configuration |
| `SetAvailability` | C | ServiceKey or BillerId, active, reason, version → Descriptor | Disable new admissions; in-flight payments still resolve |

Catalog can validate integration registration via read-only INT capability contract (no reverse dependency). Protocol mapping and secrets remain INT. Biller and service identifiers survive configuration/API changes.

### 4. PAY — Payment Processing

| Operation | Type | Input → output | Guarantee |
|---|---|---|---|
| `InquireBill` | Q | InquiryRequest(actor, serviceKey, billInputs, beneficiary) → PaymentQuote | No hold/payment/ledger entry; CAT + INT + FEE |
| `ConfirmPayment` | C | ConfirmRequest(actor, serviceKey, validated inputs, beneficiary, accepted quote, idempotency key) → PaymentResult | T1/T1R; duplicate safe; quote revalidated; wait for final result only within bounded API wait or return pending |
| `GetPayment` | Q | Actor, exact PaymentRef → PaymentSnapshot | Authorized; current true status |
| `ListPayments` | Q | Actor, filters, cursor → Page<PaymentSummary> | Payer scope/support/admin policies |
| `GetPaymentHistory` | Q | Support actor, exact reference → PaymentHistory | Compose lifecycle, AW, INT, AUD, optional refund information via APIs; Host separately queries REC; exact ref only |
| `ListSettlementPayments` | Q | BillerId, settlement period, cutoff, cursor → Page<SettlementPaymentView> | Stable snapshot/cutoff; authoritative query for REC |
| `ApplyBillerOutcome` | C/TX (internal handler) | OutcomeEvidence → PaymentResult | Idempotent T3/T4/T5, validate ref/biller/amount; ignore/log contradictory terminal outcome |
| `ResolveUnknown` | C | Support actor, reference, authoritative EvidenceRef, reason → PaymentResult | Only valid Unknown transition T3/T4; evidence independently validated by INT; audit |
| `RequestRefund` / `ReviewRefund` (optional) | C | OriginalRef, reason, key / refundRef, support decision, reason → RefundSnapshot | Separate lifecycle; completed original remains final; biller reversal capability required |

`PaymentQuote`: service key, normalized bill identifier/inputs or opaque inquiry reference, principal, fee, total, pricing/catalog versions, quotedAt, expiry if configured. `PaymentResult`: reference, status, principal, fee, total, hold state, reason code, updated quote if needed; no provider payload. `PaymentSnapshot`: reference, status, payer wallet reference, actor/beneficiary (redacted per role), service key/name snapshot, bill/pricing amounts, commission snapshot if relevant, times, reason. `PaymentHistory`: snapshot plus ordered evidence/history items (source, type, timestamp, actor, safe detail, related ref). `SettlementPaymentView`: ref, biller/service, principal/currency, final/current status, relevant times and cutoff version. `RefundSnapshot`: refund ref, original ref, approved decision, reversal evidence and posting status, amount, reason.

### 5. INT — Biller Integration

All operation DTOs canonical. Biller technical request fields, protocol versions, error codes and credentials never leak to PAY. Inquiries/status queries can retry under bounded provider policy; payment execution cannot be retried after ambiguity.

| Operation | Type | Input → output | Guarantee |
|---|---|---|---|
| `GetCapabilities` | Q | ServiceKey → IntegrationCapabilities(registered, canInquire, canQueryStatus, callback mode, optional canReverse) | No protocol branching by caller |
| `GetAvailability` | Q | BillerId → Availability(Available/Unavailable/Unknown, checkedAt) | Known unavailable rejected before hold; advisory, race possible |
| `InquireAsync` | Q | ServiceKey, ValidatedInputs, correlation → BillerInquiryResult | Canonical amount EGP, bill ref, expiry if provided, error; nonblocking I/O |
| `ClaimExecution` | C/TX | ExecutionRequest(PaymentRef, serviceKey, billRef, validated inputs, principal, actor/correlation, intentId) → ExecutionClaim(claimId, attempt status) | Unique durable claim in T2 with PAY handoff state; no network I/O |
| `DispatchClaimedPaymentAsync` | C | Newly committed ExecutionClaim + canonical request → dispatch acknowledgement/outcome evidence | Only the worker that acquired the new claim may execute once after commit; never re-execute recovered claims; no financial TX |
| `QueryStatusAsync` | Q | PaymentRef, service key, original external ref if available → OutcomeEvidence | Never re-executes; distinguish pending/definitive/inconclusive |
| `AcceptCallback` | C | Biller-specific HTTP payload and auth metadata (presentation only) → CallbackAck | Authenticate, normalize, persist/dedupe evidence and publish durable outcome; invalid ref audited |
| `ScheduleStatusQueries` | C/TX | PaymentRef, service key, UnknownSince → ScheduleAck | Persistent 1/5/15 minute jobs, once per ref/window; stop on definitive outcome |
| `GetEvidence` / `GetBillerHistory` | Q | EvidenceRef / PaymentRef → OutcomeEvidence / history | Validate provenance, no raw secrets |
| `ImportSettlementAsync` | C | BillerId, period, source ref → SettlementImportResult | Normalize authoritative file, validate completeness and duplicate import; store evidence |
| `GetSettlement` | Q | ImportId, cursor → Page<SettlementRow> + metadata | Stable immutable snapshot, checksum/complete flag |
| `ReversePaymentAsync` (optional) | C | RefundRef, original PaymentRef, amount, correlation → ReversalEvidence | Only supported mock capability; idempotent/conservative dispatch |

`OutcomeEvidence`: EvidenceId, PaymentRef, ServiceKey, outcome, authoritative flag, source (live/callback/requery/settlement), receivedAt, principal if provided, externalReference if provided, normalized reason, correlation; `Refused` only if authoritative non-execution. `SettlementRow`: normalized payment ref, principal, currency, received status/time, source row ID. `SettlementImportResult`: import ID, biller ID, period, checksum, complete/verified flag, receivedAt, rows count. A missing reference is not proof without verified complete period and no possibility of later execution. Status response and callback are at-least-once observations, not instructions to post money.

### 6. FEE — Fees & Commissions

| Operation | Type | Input → output | Guarantee |
|---|---|---|---|
| `CalculateQuote` | Q | ServiceKey, principal, at, agentAssisted → PricingQuote | Exact decimal; config, promotion precedence; no wallet change |
| `GetPricingVersion` | Q | ServiceKey → version | Authoritative confirmation check |
| `RecordCommission` | C/TX | PaymentRef, agentId, feeBase, agreedRate, amount, operationKey → CommissionRecord | At most once; same T3 as AW credit; zero fee → zero commission |
| `ReverseCommission` (optional) | C/TX | PaymentRef, refundRef, original commission ID → CommissionRecord | Immutable reversal in T10 |
| `UpsertFeeRule` / `SetPromotion` | C | Admin actor, rule or date range, expected version → RuleSnapshot | Validate nonnegative config; audit T7; no redeploy |
| `GetCommission` / `GetFeeRules` | Q | PaymentRef / filter → snapshots | Read only |

`PricingQuote`: bill amount, fee, total, agent rate and commission amount (if applicable), rule ID/version, promotion ID/version, evaluatedAt. Supported rule types: fixed, percentage/minimum, tiered, promotion override. Runtime edit affects new confirmations only; freeze accepted terms in PAY.

### 7. RISK — Fraud Checks

| Operation | Type | Input → output | Guarantee |
|---|---|---|---|
| `PreviewEligibility` | Q | Payer account, principal, total, at → EligibilityResult | Advisory, no capacity consumed |
| `ValidateAndReserve` | C/TX | EligibilityRequest(PaymentRef, payer AccountId, account snapshot/version, principal, total, attemptKey, at) → EligibilityResult | Atomic check of active blocks, velocity, single/daily limits; reserve capacity if accepted, distinct attempt counted |
| `FinalizeLimit` | C/TX | ReservationId, PaymentRef, operationKey → LimitResult | Success counted once |
| `ReleaseLimit` | C/TX | ReservationId, PaymentRef, operationKey → LimitResult | Restore original-day capacity only after definitive release |
| `RecordRejectedAttempt` | C/TX | attemptKey, payer, at, reason/decision → EligibilityResult | T1R; dedupe attempt/block; no capacity consumed |
| `SetSupportBlock` / `RemoveSupportBlock` | C | Support actor, account, reason → BlockSnapshot | Audit T7; automatic block unaffected |
| `GetLimits` / `UpdateLimitPolicy` | Q / C | Verification level; admin policy/version → LimitPolicySnapshot | Runtime configured and audited |

`EligibilityResult`: permitted, reason code, remaining daily capacity, optional reservation ID, block expiry, rule version. Lock/serialize per payer as part of T1; preserve rejection velocity/block updates deliberately. All callers use one authoritative admission API rather than separate mutable rule calls.

### 8. NOT — Notifications

| Operation | Type | Input → output | Guarantee |
|---|---|---|---|
| `EnqueueVerification` | C/internal event | VerificationRequestId, recipient destination ref, protected code/template data → DeliveryIntent | Persist intent with registration (T0 or outbox); never broker plaintext credentials |
| `HandlePaymentOutcome` | E consumer | PaymentOutcomeV1 → acknowledgement | Inbox dedupe; one notification intent per event/channel/destination |
| `HandleRefundCompleted` (optional) | E consumer | RefundCompletedV1 → acknowledgement | Same delivery guarantees |
| `GetDeliveryStatus` | Q | Actor, reference → Page<DeliverySnapshot> | Authorized, no secret/token exposure |

`DeliverySnapshot`: delivery ID, payment/verification ref, channel, state (Pending, Delivered, Undelivered), attempt count, safe failure reason, last attempt. External receipt is not required for payment commit. SMS and email have three retries after initial attempt, then Undelivered; push retry policy configurable (not specified in brief).

### 9. REC — Reconciliation

| Operation | Type | Input → output | Guarantee |
|---|---|---|---|
| `HandlePaymentOutcome` | E consumer | PaymentOutcomeV1 → acknowledgement | Projection upsert/dedupe, not payment mutation |
| `HandleSettlementReady` / `HandleNightlyRunDue` | E consumer | SettlementReadyV1 / NightlyRunDueV1 → acknowledgement | Durable run by biller/period/import/cutoff; no duplicate report |
| `RunComparison` | C/internal | ImportId, cutoff, correlation → ReconciliationRun | Match reference, principal, outcome; incomplete evidence explicitly flagged |
| `ListDiscrepancies` / `GetReport` | Q | Support actor, period/biller/status/runId → report/page | Authorized, immutable evidence refs |
| `MarkReviewed` | C | Support actor, discrepancy ID, reason → ReviewResult | Review metadata, audit; no money/state edits |
| `GetDailySummary` (optional) | Q | Admin actor, Cairo date → totals | Counts, fees, commissions, failures per biller; zero if empty |

`DiscrepancyView`: ID/run ID, payment ref, PayLink status/amount, biller status/amount, discrepancy type, evidence reference, completeness, reviewed status. Authoritative resolution invokes PAY `ResolveUnknown` via support endpoint, then REC records review, not an implicit change to terminal state.

### 10. AUD — Audit

| Operation | Type | Input → output | Guarantee |
|---|---|---|---|
| `AppendFinancial` | C/TX | FinancialAuditRecord → AuditId | Same transaction as postings; unique movement/operation identity |
| `AppendAdministrative` | C/TX | AdministrativeAuditRecord → AuditId | Same transaction as admin mutation; append only |
| `AppendSecurityOrLifecycle` | C | actor, action, target/ref, timestamp, reason, correlation → AuditId | Log invalid callbacks/transition attempts and security outcomes; may be separate durable path if original transaction rejected |
| `GetAuditHistory` | Q | Authorized staff, exact target/ref, page → Page<AuditView> | Restricted access, redacted sensitive data |

Financial record: financial transaction ID, movement ID, original initiating actor, executing actor, sender/receiver financial account ID/type, amount/currency, purpose, timestamp, correlation/payment ref nullable. Admin record: actor, target type/id, action, before/after safe snapshots, reason, timestamp, correlation. No UPDATE/DELETE operation. Payment history itself belongs to PAY; AUD is not a second payment state store.

### 11. Shared infrastructure contracts

| Contract | Semantics |
|---|---|
| `ITransactionCoordinator.ExecuteAsync(work)` | Supplies shared connection/transaction context to authorized participants; only coordinator commits; rollback on failure; retry pure DB work only. Context not part of external API. |
| `IEventPublisher.Enqueue(event, tx)` | Add event to producer outbox inside transaction; no broker I/O inside transaction. |
| `IEventHandler<T>.HandleAsync(event)` | Consumer inbox and local work commit before acknowledgement; duplicate event no second effect. |
| `IJobScheduler.Schedule(jobKey, dueAt, payload, tx)` | Persist unique scheduled job; retries bounded; execution dispatch has separate no-retry claim. Accepted TopUpNet persists a final-confirmation deadline job; it emits inconclusive evidence only if still awaiting a final result. |
| `IClock.UtcNow` | Testable time, explicit Cairo conversion; no wall-clock dependence in domain tests. |
| `IActorContext` | Authenticated actor and original initiator/correlation propagated to deferred work; never accept arbitrary role claims from request DTO. |

Infrastructure implementations injected through composition root; module teams may use own abstractions behind these stable boundaries.

### 12. Event contracts (version 1)

Envelope: `EventId`, `EventType`, `SchemaVersion`, `OccurredAtUtc`, `Producer`, `CorrelationId`, `CausationId`, aggregate reference/version where applicable. JSON-compatible payload, no domain object graphs or secrets. At-least-once delivery; consumers do not rely on global ordering. Schema changes backward compatible or new version; consumer idempotency by event ID + semantic operation key. Events only after committed state via outbox.

| Event | Producer | Consumers | Payload (in addition to envelope) |
|---|---|---|---|
| `BillerOutcomeObservedV1` | INT | PAY | OutcomeEvidence fields; evidence ID, normalized status, ref, amount, source, authoritative flag |
| `PaymentOutcomeV1` | PAY | NOT, REC | PaymentRef, aggregateVersion, service/biller ID/name, outcome `Completed` or `Refunded` (failure reason), principal, fee, total, commission, payer account ref, beneficiary contact reference or protected destination, occurredAt; not emitted twice |
| `PaymentUnknownV1` | PAY | REC (projection) | ref, service, amount, current status, unknownSince, version; no release instruction |
| `PaymentHeldV1` | PAY | REC (if projection includes pending) | ref, biller/service, principal, state/version, occurredAt |
| `SettlementReadyV1` | INT | REC | ImportId, BillerId, period, checksum, complete flag, receivedAt |
| `NightlyRunDueV1` | Host scheduler | REC | RunKey, period, cutoff, dueAt; durable scheduled trigger |
| `VerificationRequestedV1` | AW | NOT | VerificationRequestId, recipient ref and protected short-lived template data reference; no password/OTP plaintext on broker |
| `RefundCompletedV1` (optional) | PAY | NOT, REC | RefundRef, original ref, gross amount, commission reversed, payer, occurredAt |

`PaymentOutcomeV1` failure emitted after release T4 so notifications cannot report money returned before commit. The event can carry delivery routing data only as minimally necessary; protected contact resolution in AW or a secure authorized reference for unregistered beneficiaries. INT normalizes/persists callback before acknowledging; a crash after evidence persistence is recovered by its outbox. PAY does not ask NOT/REC to handle their own registrations; composition root wires subscribers. For reconciliation projection, apply newer aggregate version only, maintain completeness or verify with owner query at cutoff. Optional events need not be enabled if FR-27/28 not built.
