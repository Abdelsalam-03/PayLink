using System.Collections.Immutable;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Contracts.Events;
using PayLink.Payments.Contracts.Interfaces;
using PayLink.Payments.Contracts.Queries;
using PayLink.Reconciliation.Application;
using PayLink.Reconciliation.Contracts;
using PayLink.Reconciliation.Contracts.Commands;
using PayLink.Reconciliation.Contracts.DTOs;
using PayLink.Reconciliation.Contracts.Queries;
using PayLink.Reconciliation.Domain;
using PayLink.Testing;

namespace PayLink.Reconciliation.Tests;

public sealed class ReconciliationApplicationTests
{
    private static readonly Guid BillerId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly ServiceKey Service = new(BillerId, Guid.Parse("20000000-0000-0000-0000-000000000002"));
    private static readonly DateOnly CairoDay = new(2026, 12, 15);
    private static readonly DateTimeOffset Cutoff = new(2026, 12, 15, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ProjectionHandlers_EnforceMonotonicAggregateVersion_IgnoringOutOfOrderEvents()
    {
        var clock = new TestClock(Cutoff);
        var repo = new InMemoryReconciliationRepository();
        var tx = new FakeTransactionContext();

        var heldHandler = new PaymentHeldProjectionHandler(repo);
        var unknownHandler = new PaymentUnknownProjectionHandler(repo);
        var outcomeHandler = new PaymentOutcomeProjectionHandler(repo);

        await heldHandler.HandleAsync(new EventEnvelope<PaymentHeldV1>(
            Meta("PaymentHeldV1"), new PaymentHeldV1("PAY-PROJ", Service, new Money(100m), PaymentStatus.FundsHeld, 1, clock.UtcNow)), tx);

        await outcomeHandler.HandleAsync(new EventEnvelope<PaymentOutcomeV1>(
            Meta("PaymentOutcomeV1"),
            new PaymentOutcomeV1("PAY-PROJ", 3, Service, "ElectroCo", "Electricity",
                PaymentTerminalOutcome.Completed, new Money(100m), new Money(2.50m), new Money(102.50m),
                null, Guid.NewGuid(), null, clock.UtcNow, null)), tx);

        // Stale v2 arrives late -> must NOT overwrite v3 Completed
        await unknownHandler.HandleAsync(new EventEnvelope<PaymentUnknownV1>(
            Meta("PaymentUnknownV1"),
            new PaymentUnknownV1("PAY-PROJ", Service, new Money(100m), PaymentStatus.Unknown, clock.UtcNow, 2)), tx);

        var projection = repo.GetProjection("PAY-PROJ");
        Assert.NotNull(projection);
        Assert.Equal(3, projection!.AggregateVersion);
        Assert.Equal(PaymentStatus.Completed, projection.Status);
    }

    [Fact]
    public async Task TriggerHandlers_ScheduleComparisonJobsForSettlementReadyAndNightlyDue()
    {
        var clock = new TestClock(Cutoff);
        var repo = new InMemoryReconciliationRepository();
        var scheduler = new InMemoryJobScheduler();
        var settlementHandler = new SettlementReadyHandler(repo, scheduler, clock);
        var nightlyHandler = new NightlyRunDueHandler(repo, scheduler);

        var importId = Guid.NewGuid();
        await settlementHandler.HandleAsync(new EventEnvelope<SettlementReadyV1>(
            Meta("SettlementReadyV1"),
            new SettlementReadyV1(importId, BillerId, CairoDay, "chk-1", true, Cutoff)), new FakeTransactionContext());

        Assert.Single(scheduler.Jobs);
        Assert.Equal($"reconcile:{importId:D}", scheduler.Jobs[0].JobKey);

        // Nightly trigger also schedules any uncompared imports for that CairoDay (deduped by jobKey)
        var uncomparedImportId = Guid.NewGuid();
        await repo.UpsertSettlementImportAsync(
            new SettlementImportRecord(uncomparedImportId, BillerId, CairoDay, "chk-2", true, Cutoff, null),
            new FakeTransactionContext(), default);

        await nightlyHandler.HandleAsync(new EventEnvelope<NightlyRunDueV1>(
            Meta("NightlyRunDueV1"),
            new NightlyRunDueV1($"nightly:{CairoDay:yyyy-MM-dd}", CairoDay, Cutoff, Cutoff)), new FakeTransactionContext());

        Assert.Equal(2, scheduler.Jobs.Count);
        Assert.Contains(scheduler.Jobs, j => j.JobKey == $"reconcile:{uncomparedImportId:D}" && j.Payload.CutoffUtc == Cutoff);
    }

    [Fact]
    public async Task RunComparisonAndReview_PagesSources_DetectsHc7_IsIdempotent_AndAuditsReviewWithRollback()
    {
        var clock = new TestClock(Cutoff);
        var repo = new InMemoryReconciliationRepository();
        var tx = new FakeTransactionCoordinator(repo);
        var importId = Guid.NewGuid();
        var support = new ActorContext(Guid.NewGuid(), ActorRole.Support, "corr-rec");

        var integration = new ContractFake<IBillerIntegrationApi>();
        integration.Handle(i => i.GetSettlementAsync(default!, default), inv =>
        {
            var query = inv.Argument<GetSettlementQuery>(0);
            var import = new SettlementImportResult(importId, BillerId, CairoDay, "chk", true, true, Cutoff, 2);
            var page = query.Page.Cursor is null
                ? new Page<SettlementRow>([new SettlementRow("PAY-MATCH", new Money(350m), BillerOutcome.Confirmed, Cutoff, "r1")], query.Page, "p2")
                : new Page<SettlementRow>([new SettlementRow("PAY-HC7", new Money(200m), BillerOutcome.Confirmed, Cutoff, "r2")], query.Page, null);
            return Task.FromResult(Result<SettlementPage>.Success(new SettlementPage(import, page), "corr-int"));
        });

        var payments = new ContractFake<IPaymentsApi>();
        payments.Handle(p => p.ListSettlementPaymentsAsync(default!, default), inv =>
        {
            var query = inv.Argument<SettlementPaymentsQuery>(0);
            var page = query.Page.Cursor is null
                ? new Page<SettlementPaymentView>(
                    [new SettlementPaymentView("PAY-MATCH", Service, new Money(350m), PaymentStatus.Completed, Cutoff.AddHours(-2), Cutoff.AddHours(-1), Cutoff.AddHours(-1), 3)],
                    query.Page, "p2")
                : new Page<SettlementPaymentView>(
                    [new SettlementPaymentView("PAY-HC7", Service, new Money(200m), PaymentStatus.Failed, Cutoff.AddHours(-2), Cutoff.AddHours(-1), Cutoff.AddHours(-1), 3)],
                    query.Page, null);
            return Task.FromResult(Result<Page<SettlementPaymentView>>.Success(page, "corr-pay"));
        });

        var failAudit = false;
        var audit = new ContractFake<IAuditApi>();
        audit.Handle(a => a.AppendAdministrativeAsync(default!, default!, default), inv =>
        {
            var rec = inv.Argument<AdministrativeAuditRecord>(0);
            return Task.FromResult(failAudit
                ? Result<AuditId>.Failure(ErrorCode.TransientInfrastructureError, rec.CorrelationId)
                : Result<AuditId>.Success(new AuditId(Guid.NewGuid()), rec.CorrelationId));
        });

        var service = new ReconciliationService(repo, tx, clock, integration.Api, payments.Api, audit.Api);

        var runResult = await service.RunComparisonAsync(new RunComparisonCommand(importId, Cutoff, "corr-rec"));
        Assert.True(runResult.IsSuccess);
        Assert.Equal(1, runResult.Value!.DiscrepancyCount);

        // Idempotent rerun returns same RunId
        var rerun = await service.RunComparisonAsync(new RunComparisonCommand(importId, Cutoff, "corr-rec"));
        Assert.True(rerun.IsSuccess);
        Assert.Equal(runResult.Value.RunId, rerun.Value!.RunId);

        // Support report query shows HC7 discrepancy
        var report = await service.GetReportAsync(new GetReportQuery(support, runResult.Value.RunId, new PageRequest(10)));
        Assert.True(report.IsSuccess);
        var discrepancy = Assert.Single(report.Value!.Discrepancies.Items);
        Assert.Equal(DiscrepancyType.OutcomeMismatch, discrepancy.Type);
        Assert.Equal("PAY-HC7", discrepancy.PaymentReference);

        // Customer forbidden from review
        var forbidden = await service.MarkReviewedAsync(new MarkReviewedCommand(
            new ActorContext(Guid.NewGuid(), ActorRole.Customer, "c"), discrepancy.DiscrepancyId, "reason"));
        Assert.Equal(ErrorCode.Forbidden, forbidden.Error);

        // Audit failure rolls back review
        failAudit = true;
        var rolledBack = await service.MarkReviewedAsync(new MarkReviewedCommand(
            support, discrepancy.DiscrepancyId, "Checked with ElectroCo"));
        Assert.False(rolledBack.IsSuccess);
        failAudit = false;

        // Valid review succeeds, then repeat review returns InvalidTransition
        var reviewed = await service.MarkReviewedAsync(new MarkReviewedCommand(
            support, discrepancy.DiscrepancyId, "Escalated to resolve unknown"));
        Assert.True(reviewed.IsSuccess);
        Assert.Equal(DiscrepancyReviewState.Reviewed, reviewed.Value!.ReviewState);

        var repeatReview = await service.MarkReviewedAsync(new MarkReviewedCommand(
            support, discrepancy.DiscrepancyId, "Second review"));
        Assert.Equal(ErrorCode.InvalidTransition, repeatReview.Error);
    }

    [Fact]
    public async Task MarkReviewed_ConcurrentReviewRaceOnWrite_ReturnsInvalidTransitionWithoutAudit()
    {
        var clock = new TestClock(Cutoff);
        var repo = new InMemoryReconciliationRepository();
        var tx = new FakeTransactionCoordinator(repo);
        var importId = Guid.NewGuid();
        var support = new ActorContext(Guid.NewGuid(), ActorRole.Support, "corr-race");

        var integration = new ContractFake<IBillerIntegrationApi>();
        integration.Respond(i => i.GetSettlementAsync(default!, default),
            Result<SettlementPage>.Success(new SettlementPage(
                new SettlementImportResult(importId, BillerId, CairoDay, "chk", true, true, Cutoff, 1),
                new Page<SettlementRow>([new SettlementRow("PAY-RACE", new Money(200m), BillerOutcome.Confirmed, Cutoff, "r1")],
                    new PageRequest(200), null)), "corr-int"));
        var payments = new ContractFake<IPaymentsApi>();
        payments.Respond(p => p.ListSettlementPaymentsAsync(default!, default),
            Result<Page<SettlementPaymentView>>.Success(new Page<SettlementPaymentView>(
                [new SettlementPaymentView("PAY-RACE", Service, new Money(200m), PaymentStatus.Failed, Cutoff.AddHours(-1), Cutoff.AddHours(-1), Cutoff.AddHours(-1), 3)],
                new PageRequest(200), null), "corr-pay"));

        var auditCalls = 0;
        var audit = new ContractFake<IAuditApi>();
        audit.Handle(a => a.AppendAdministrativeAsync(default!, default!, default), inv =>
        {
            auditCalls++;
            var rec = inv.Argument<AdministrativeAuditRecord>(0);
            return Task.FromResult(Result<AuditId>.Success(new AuditId(Guid.NewGuid()), rec.CorrelationId));
        });

        var service = new ReconciliationService(repo, tx, clock, integration.Api, payments.Api, audit.Api);
        var run = await service.RunComparisonAsync(new RunComparisonCommand(importId, Cutoff, "corr-race"));
        var report = await service.GetReportAsync(new GetReportQuery(support, run.Value!.RunId, new PageRequest(10)));
        var discrepancy = Assert.Single(report.Value!.Discrepancies.Items);

        repo.SimulateConcurrentReviewConflict = true;
        var raceResult = await service.MarkReviewedAsync(new MarkReviewedCommand(
            support, discrepancy.DiscrepancyId, "Concurrent attempt"));

        Assert.Equal(ErrorCode.InvalidTransition, raceResult.Error);
        Assert.Equal(0, auditCalls);
    }

    private static EventMetadata Meta(string eventType) =>
        new(Guid.NewGuid(), eventType, 1, Cutoff, "Test", "corr-rec");

    private sealed class FakeTransactionContext : ITransactionContext;

    private sealed class FakeTransactionCoordinator(InMemoryReconciliationRepository repo) : ITransactionCoordinator
    {
        public async Task<T> ExecuteAsync<T>(
            Func<ITransactionContext, CancellationToken, Task<TransactionDecision<T>>> work,
            CancellationToken cancellationToken = default)
        {
            var snap = repo.Snapshot();
            var decision = await work(new FakeTransactionContext(), cancellationToken);
            if (!decision.ShouldCommit)
            {
                repo.Restore(snap);
            }
            return decision.Value;
        }
    }

    private sealed class InMemoryJobScheduler : IJobScheduler
    {
        public List<ScheduledJob<ReconciliationComparisonJobPayload>> Jobs { get; } = [];

        public Task<bool> ScheduleAsync<T>(
            ScheduledJob<T> job, ITransactionContext transaction, CancellationToken cancellationToken = default)
        {
            if (job is ScheduledJob<ReconciliationComparisonJobPayload> typed && Jobs.All(j => j.JobKey != typed.JobKey))
            {
                Jobs.Add(typed);
                return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }

        public Task<bool> CancelAsync(string jobKey, ITransactionContext transaction, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class InMemoryReconciliationRepository : IReconciliationRepository
    {
        public bool SimulateConcurrentReviewConflict { get; set; }
        private Dictionary<string, PaymentProjectionRecord> projections = new(StringComparer.Ordinal);
        private Dictionary<Guid, SettlementImportRecord> imports = [];
        private Dictionary<Guid, ReconciliationRun> runs = [];
        private Dictionary<Guid, DiscrepancyRecord> discrepancies = [];

        public PaymentProjectionRecord? GetProjection(string paymentRef) => projections.GetValueOrDefault(paymentRef);

        internal (Dictionary<string, PaymentProjectionRecord>, Dictionary<Guid, SettlementImportRecord>,
            Dictionary<Guid, ReconciliationRun>, Dictionary<Guid, DiscrepancyRecord>) Snapshot() =>
            (new(projections, StringComparer.Ordinal), new(imports), new(runs), new(discrepancies));

        internal void Restore(
            (Dictionary<string, PaymentProjectionRecord> P, Dictionary<Guid, SettlementImportRecord> I,
            Dictionary<Guid, ReconciliationRun> R, Dictionary<Guid, DiscrepancyRecord> D) snap)
        {
            projections = snap.P;
            imports = snap.I;
            runs = snap.R;
            discrepancies = snap.D;
        }

        public Task UpsertPaymentProjectionAsync(PaymentProjectionRecord projection, ITransactionContext tx, CancellationToken ct)
        {
            if (!projections.TryGetValue(projection.PaymentReference, out var existing)
                || projection.AggregateVersion > existing.AggregateVersion)
            {
                projections[projection.PaymentReference] = projection;
            }
            return Task.CompletedTask;
        }

        public Task UpsertSettlementImportAsync(SettlementImportRecord import, ITransactionContext tx, CancellationToken ct)
        {
            if (!imports.ContainsKey(import.ImportId))
            {
                imports[import.ImportId] = import;
            }
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<SettlementImportRecord>> ListUncomparedImportsForDayAsync(
            DateOnly cairoDay, ITransactionContext tx, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SettlementImportRecord>>(
                imports.Values.Where(i => i.CairoDay == cairoDay && i.ComparedRunId is null).ToArray());

        public Task<ReconciliationRun?> GetRunByImportAndCutoffAsync(
            Guid importId, DateTimeOffset cutoffUtc, ITransactionContext tx, CancellationToken ct) =>
            Task.FromResult(runs.Values.FirstOrDefault(r => r.ImportId == importId && r.CutoffUtc == cutoffUtc));

        public Task<ReconciliationRun?> GetRunByIdAsync(Guid runId, ITransactionContext tx, CancellationToken ct) =>
            Task.FromResult(runs.GetValueOrDefault(runId));

        public Task<ReconciliationRun> InsertRunAndDiscrepanciesAsync(
            ReconciliationRun run, IReadOnlyList<DiscrepancyRecord> items, ITransactionContext tx, CancellationToken ct)
        {
            runs[run.RunId] = run;
            foreach (var d in items)
            {
                discrepancies[d.DiscrepancyId] = d;
            }
            if (imports.TryGetValue(run.ImportId, out var imp))
            {
                imports[run.ImportId] = imp with { ComparedRunId = run.RunId };
            }
            return Task.FromResult(run);
        }

        public Task<IReadOnlyList<ReconciliationRun>> ListRunsAsync(
            DateOnly? cairoDay, Guid? billerId, bool? isEvidenceComplete, (DateTimeOffset CompletedAtUtc, Guid RunId)? cursor, int limit, ITransactionContext tx, CancellationToken ct)
        {
            var items = runs.Values
                .Where(r => (!cairoDay.HasValue || r.CairoDay == cairoDay.Value)
                    && (!billerId.HasValue || r.BillerId == billerId.Value)
                    && (!isEvidenceComplete.HasValue || r.IsEvidenceComplete == isEvidenceComplete.Value)
                    && (!cursor.HasValue || r.CompletedAtUtc < cursor.Value.CompletedAtUtc
                        || (r.CompletedAtUtc == cursor.Value.CompletedAtUtc && r.RunId.CompareTo(cursor.Value.RunId) < 0)))
                .OrderByDescending(r => r.CompletedAtUtc)
                .ThenByDescending(r => r.RunId)
                .Take(limit)
                .ToArray();
            return Task.FromResult<IReadOnlyList<ReconciliationRun>>(items);
        }

        public Task<IReadOnlyList<DiscrepancyRecord>> ListDiscrepanciesAsync(
            DateOnly? cairoDay, Guid? billerId, Guid? runId, DiscrepancyReviewState? reviewState, string? paymentReference, Guid? afterDiscrepancyId, int limit, ITransactionContext tx, CancellationToken ct)
        {
            var items = discrepancies.Values
                .Where(d => (!cairoDay.HasValue || d.CairoDay == cairoDay.Value)
                    && (!billerId.HasValue || d.BillerId == billerId.Value)
                    && (!runId.HasValue || d.RunId == runId.Value)
                    && (!reviewState.HasValue || d.ReviewState == reviewState.Value)
                    && (string.IsNullOrWhiteSpace(paymentReference) || d.PaymentReference == paymentReference)
                    && (!afterDiscrepancyId.HasValue || d.DiscrepancyId.CompareTo(afterDiscrepancyId.Value) > 0))
                .OrderBy(d => d.DiscrepancyId)
                .Take(limit)
                .ToArray();
            return Task.FromResult<IReadOnlyList<DiscrepancyRecord>>(items);
        }

        public Task<DiscrepancyRecord?> GetDiscrepancyByIdAsync(Guid discrepancyId, ITransactionContext tx, CancellationToken ct, bool forUpdate = false) =>
            Task.FromResult(discrepancies.GetValueOrDefault(discrepancyId));

        public Task<bool> TryMarkDiscrepancyReviewedAsync(DiscrepancyRecord updated, ITransactionContext tx, CancellationToken ct)
        {
            if (SimulateConcurrentReviewConflict || !discrepancies.TryGetValue(updated.DiscrepancyId, out var current)
                || current.ReviewState != DiscrepancyReviewState.PendingReview)
            {
                return Task.FromResult(false);
            }

            discrepancies[updated.DiscrepancyId] = updated;
            return Task.FromResult(true);
        }
    }
}
