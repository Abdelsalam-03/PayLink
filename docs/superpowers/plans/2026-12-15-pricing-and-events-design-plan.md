# PayLink Part 4 — Pricing & Events (Baseline) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (chosen by user) or superpowers:subagent-driven-development to implement this plan task-by-task.

**Goal:** Implement `PayLink.Fees`, `PayLink.Notifications`, and `PayLink.Reconciliation` on the baseline PostgreSQL outbox/inbox/job foundation, expose `/api/v1` endpoints, verify with unit, HC5/HC7, architecture, and `[PostgresFact]` tests, and update `docs/prompt-log.md`.

**Architecture:** Modular monolith with `internal` Domain/Application/Infrastructure/Presentation layers, parameterized Npgsql repositories using `PostgresCommandFactory`, Strategy (`FEE`), Observer + `IJobScheduler` (`NOT`, `REC`), and Minimal API endpoints mapped via `ModuleRegistration`.

**Tech Stack:** .NET 10, ASP.NET Core Minimal APIs, Npgsql 10.0.4, xUnit 2.9.3.

**Spec:** `docs/superpowers/specs/2026-12-15-pricing-and-events-design.md`

## Global Constraints
- Wrap `d:\'\Web\paylink\...` paths in double quotes in PowerShell.
- Keep exact 5 folders per module (`Contracts`, `Presentation`, `Application`, `Domain`, `Infrastructure`).
- Only `PayLink.<Module>.Contracts.*` and `ModuleRegistration` are `public`; all other types are `internal`.
- No new `.csproj` files under `src/`, no new NuGet packages, no cross-schema SQL, no external I/O inside T9 inbox transactions, no nested commits.
- Keep `PayLink.Api` runnable even while sibling modules (`Audit`, `AccountsWallet`, `Payments`, `Integration`) are unimplemented (use `Scoped` registrations for services depending on sibling APIs).
- Pass `dotnet format PayLink.slnx --verify-no-changes --no-restore`, Release build, and all tests.

## Review Focus
1. Cairo calendar-day promotion boundary (`FEE`): UTC `2026-12-01T22:30:00Z` -> Cairo `2026-12-02`.
2. Commission idempotency replay vs `IdempotencyConflict` (`FEE`).
3. Duplicate `PaymentOutcomeV1` & HC5 1+3 retry exhaustion -> `Undelivered` (`NOT`).
4. Monotonic `AggregateVersion` guard, incomplete settlement (`IsComplete = false`), & HC7 `OutcomeMismatch` (`REC`).
5. Role authorization (`Administrator`/`Support`) & transactional `IAuditApi` rollback (`FEE`, `REC`, `NOT`).

## Tasks
- Task 0: Worktree, baseline test verification, spec/plan docs.
- Task 1: `PayLink.Fees` Domain (Strategy, Cairo dates, commission math, validation).
- Task 2: `PayLink.Fees` Application, Postgres migration/repo, Presentation, integration tests.
- Task 3: `PayLink.Notifications` Domain (templates, sanitizer, delivery retry state machine).
- Task 4: `PayLink.Notifications` Application observers/jobs (HC5), Postgres migration/repo, Presentation, integration tests.
- Task 5: `PayLink.Reconciliation` Domain (`ReconciliationComparer`, HC7).
- Task 6: `PayLink.Reconciliation` Application observers/jobs/review, Postgres migration/repo, Presentation, integration tests.
- Task 7: `PayLink.Api` composition, `appsettings.json`, `docs/prompt-log.md`, final review & verification.
