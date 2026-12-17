# PayLink Part 4 — Pricing & Events (Baseline) Design

**Date:** 2026-12-15
**Branch:** `feature/business-events`
**Scope:** Baseline implementation of `PayLink.Fees` (FEE), `PayLink.Notifications` (NOT), and `PayLink.Reconciliation` (REC) on the PostgreSQL 17 transactional outbox/inbox/job foundation (RabbitMQ evolution deferred to a follow-up PR; optional FR-27 and FR-28 deferred).

## Intent & Constraints
- Deliver production implementations, PostgreSQL schema migrations (`fees`, `notifications`, `reconciliation`), `/api/v1` endpoints, and automated unit + `[PostgresFact]` tests for Part 4.
- Adhere strictly to `ModuleArchitectureTests`: only `PayLink.<Module>.Contracts.*` and `ModuleRegistration` are `public`; all internal domain/application/infrastructure/presentation types are `internal`.
- Use exact `decimal` arithmetic (`MidpointRounding.AwayFromZero`, 2 decimal places for EGP) and `Africa/Cairo` calendar days for promotions.
- Keep T9 inbox handlers purely local (write state + schedule durable jobs via `IJobScheduler`); execute external notification delivery and cross-module reconciliation queries inside `IJobHandler<T>` outside DB transactions.
- Enlist in caller `ITransactionContext` wherever supplied (e.g., `ICommissionsApi.RecordCommissionAsync`, `IFeesApi.CalculateQuoteAsync`, `IVerificationDelivery.EnqueueVerificationAsync`) with zero nested commits.

## Approaches Considered
1. **Direct Npgsql repositories + shared `IJobScheduler` + Strategy & Observer (Selected):** Parameterized SQL via `PostgresCommandFactory` and `AddPayLinkMigration`, Strategy for `FEE`, Observer handlers + durable jobs for `NOT`/`REC`. Zero new NuGet packages, shares the foundation's `ITransactionContext` natively, and preserves the RabbitMQ transport swap seam.
2. **EF Core per-module `DbContext` + custom background workers:** Rejected because `PostgresTransactionContext` is `internal` to `BuildingBlocks.Infrastructure` and extra workers duplicate `DurableQueue`/`TechnicalWorker`.
3. **Direct Npgsql + inline event-handler execution:** Rejected because running cross-module reconciliation queries inside T9 violates the no-I/O-in-inbox-transaction rule.

## Module Design Summary
- **`PayLink.Fees` (`fees` schema):** `IFeeCalculationStrategy` (`FixedFeeStrategy`, `PercentageFeeStrategy`, `TieredFeeStrategy`) + active biller promotion override (`0.00 EGP` in Cairo date range), `fees.pricing_revision_seq` shared monotonic revision across rules and promotions, T3 idempotent `ICommissionsApi` (40% default rate), T7 admin CRUD + `IAuditApi.AppendAdministrativeAsync`, and `/api/v1/admin/fees*` + `/api/v1/admin/promotions/{billerId}`.
- **`PayLink.Notifications` (`notifications` schema):** Observer handlers for `VerificationRequestedV1` and `PaymentOutcomeV1`, channel delivery intents (`Sms`, `Push`, `Email`) deduped per `(reference_kind, reference_value, channel, destination_ref)`, `IJobScheduler` delivery jobs (`notifications.deliver`) with 1 initial + 3 retries (`Undelivered` on exhaustion, sanitized failure reason, HC5 non-blocking), and `/api/v1/support/payments/{reference}/notifications`.
- **`PayLink.Reconciliation` (`reconciliation` schema):** Monotonic `AggregateVersion` projection observers (`PaymentHeldV1`, `PaymentUnknownV1`, `PaymentOutcomeV1`), `SettlementReadyV1` & `NightlyRunDueV1` trigger observers, pure `ReconciliationComparer` (`MissingFromPayLink`, `MissingFromSettlement`, `AmountMismatch`, `OutcomeMismatch` for HC7, `IsEvidenceComplete` propagation), atomic T8 run + discrepancy storage (report-only), T7/T8 Support `MarkReviewedAsync` + `IAuditApi.AppendAdministrativeAsync`, and `/api/v1/support/reconciliation/*`.
