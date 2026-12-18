using System.Collections.Immutable;
using System.Globalization;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Contracts.Interfaces;
using PayLink.Payments.Contracts.Queries;
using PayLink.Reconciliation.Contracts;
using PayLink.Reconciliation.Contracts.Commands;
using PayLink.Reconciliation.Contracts.DTOs;
using PayLink.Reconciliation.Contracts.Interfaces;
using PayLink.Reconciliation.Contracts.Queries;
using PayLink.Reconciliation.Domain;

namespace PayLink.Reconciliation.Application;

internal sealed class ReconciliationService(
    IReconciliationRepository repository,
    ITransactionCoordinator coordinator,
    IClock clock,
    IBillerIntegrationApi? integration = null,
    IPaymentsApi? payments = null,
    IAuditApi? audit = null) : IReconciliationApi, IReconciliationComparison
{
    internal const string CompareJobType = "reconciliation.compare";
    private const int SourcePageLimit = 200;

    public async Task<Result<ReconciliationRun>> RunComparisonAsync(
        RunComparisonCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.ImportId == Guid.Empty || string.IsNullOrWhiteSpace(command.CorrelationId))
        {
            return Result<ReconciliationRun>.Failure(ErrorCode.InvalidInput, Guid.NewGuid().ToString("N"));
        }

        var cutoffUtc = command.CutoffUtc.ToUniversalTime();
        var existingRun = await coordinator.ExecuteAsync(async (tx, ct) =>
            TransactionDecision<ReconciliationRun?>.Rollback(
                await repository.GetRunByImportAndCutoffAsync(command.ImportId, cutoffUtc, tx, ct)),
            cancellationToken);

        if (existingRun is not null)
        {
            return Result<ReconciliationRun>.Success(existingRun, command.CorrelationId);
        }

        if (integration is null || payments is null)
        {
            return Result<ReconciliationRun>.Failure(ErrorCode.TransientInfrastructureError, command.CorrelationId);
        }

        var settlementLoad = await LoadSettlementRowsAsync(command.ImportId, command.CorrelationId, cancellationToken);
        if (!settlementLoad.IsSuccess || settlementLoad.Value is null)
        {
            return Result<ReconciliationRun>.Failure(
                settlementLoad.Error ?? ErrorCode.TransientInfrastructureError, command.CorrelationId);
        }

        var (import, settlementRows) = settlementLoad.Value.Value;
        var paymentsLoad = await LoadPayLinkPaymentsAsync(
            import.BillerId, import.CairoDay, cutoffUtc, command.CorrelationId, cancellationToken);
        if (!paymentsLoad.IsSuccess)
        {
            return Result<ReconciliationRun>.Failure(
                paymentsLoad.Error ?? ErrorCode.TransientInfrastructureError, command.CorrelationId);
        }

        var runId = Guid.NewGuid();
        var discrepancies = ReconciliationComparer.Compare(runId, import, settlementRows, paymentsLoad.Value!);
        var run = new ReconciliationRun(
            runId,
            import.ImportId,
            import.BillerId,
            import.CairoDay,
            cutoffUtc,
            clock.UtcNow,
            import.IsComplete && import.IsVerified,
            discrepancies.Length);

        var persisted = await coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var raceWinner = await repository.GetRunByImportAndCutoffAsync(command.ImportId, cutoffUtc, tx, ct);
            if (raceWinner is not null)
            {
                return TransactionDecision<ReconciliationRun>.Rollback(raceWinner);
            }

            var inserted = await repository.InsertRunAndDiscrepanciesAsync(run, discrepancies, tx, ct);
            return TransactionDecision<ReconciliationRun>.Commit(inserted);
        }, cancellationToken);

        return Result<ReconciliationRun>.Success(persisted, command.CorrelationId);
    }

    public Task<Result<Page<ReconciliationRun>>> ListReportsAsync(
        ListReportsQuery query,
        CancellationToken cancellationToken = default)
    {
        if (TryAuthorizeSupport(query.Actor, out var authError))
        {
            return Task.FromResult(Result<Page<ReconciliationRun>>.Failure(authError, query.Actor.CorrelationId));
        }

        if (query.Page.Limit is < 1 or > 100
            || !TryParseRunCursor(query.Page.Cursor, out var cursor))
        {
            return Task.FromResult(Result<Page<ReconciliationRun>>.Failure(
                ErrorCode.InvalidInput, query.Actor.CorrelationId));
        }

        return coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var rows = await repository.ListRunsAsync(
                query.CairoDay, query.BillerId, query.IsEvidenceComplete, cursor, query.Page.Limit + 1, tx, ct);
            var hasMore = rows.Count > query.Page.Limit;
            var items = rows.Take(query.Page.Limit).ToImmutableArray();
            var nextCursor = hasMore ? FormatRunCursor(items[^1]) : null;
            var page = new Page<ReconciliationRun>(items, query.Page, nextCursor);
            return TransactionDecision<Result<Page<ReconciliationRun>>>.Rollback(
                Result<Page<ReconciliationRun>>.Success(page, query.Actor.CorrelationId));
        }, cancellationToken);
    }

    public Task<Result<Page<DiscrepancyView>>> ListDiscrepanciesAsync(
        ListDiscrepanciesQuery query,
        CancellationToken cancellationToken = default)
    {
        if (TryAuthorizeSupport(query.Actor, out var authError))
        {
            return Task.FromResult(Result<Page<DiscrepancyView>>.Failure(authError, query.Actor.CorrelationId));
        }

        if (query.Page.Limit is < 1 or > 100
            || !TryParseGuidCursor(query.Page.Cursor, out var afterDiscrepancyId))
        {
            return Task.FromResult(Result<Page<DiscrepancyView>>.Failure(
                ErrorCode.InvalidInput, query.Actor.CorrelationId));
        }

        return coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var rows = await repository.ListDiscrepanciesAsync(
                query.CairoDay, query.BillerId, query.RunId, query.ReviewState,
                query.PaymentReference, afterDiscrepancyId, query.Page.Limit + 1, tx, ct);

            var hasMore = rows.Count > query.Page.Limit;
            var items = rows.Take(query.Page.Limit).Select(r => r.ToView()).ToImmutableArray();
            var nextCursor = hasMore ? items[^1].DiscrepancyId.ToString("D") : null;
            var page = new Page<DiscrepancyView>(items, query.Page, nextCursor);
            return TransactionDecision<Result<Page<DiscrepancyView>>>.Rollback(
                Result<Page<DiscrepancyView>>.Success(page, query.Actor.CorrelationId));
        }, cancellationToken);
    }

    public Task<Result<ReconciliationReport>> GetReportAsync(
        GetReportQuery query,
        CancellationToken cancellationToken = default)
    {
        if (TryAuthorizeSupport(query.Actor, out var authError))
        {
            return Task.FromResult(Result<ReconciliationReport>.Failure(authError, query.Actor.CorrelationId));
        }

        if (query.RunId == Guid.Empty || query.Page.Limit is < 1 or > 100
            || !TryParseGuidCursor(query.Page.Cursor, out var afterDiscrepancyId))
        {
            return Task.FromResult(Result<ReconciliationReport>.Failure(
                ErrorCode.InvalidInput, query.Actor.CorrelationId));
        }

        return coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var run = await repository.GetRunByIdAsync(query.RunId, tx, ct);
            if (run is null)
            {
                return TransactionDecision<Result<ReconciliationReport>>.Rollback(
                    Result<ReconciliationReport>.Failure(ErrorCode.NotFound, query.Actor.CorrelationId));
            }

            var rows = await repository.ListDiscrepanciesAsync(
                null, null, query.RunId, null, null, afterDiscrepancyId, query.Page.Limit + 1, tx, ct);
            var hasMore = rows.Count > query.Page.Limit;
            var items = rows.Take(query.Page.Limit).Select(r => r.ToView()).ToImmutableArray();
            var nextCursor = hasMore ? items[^1].DiscrepancyId.ToString("D") : null;
            var page = new Page<DiscrepancyView>(items, query.Page, nextCursor);

            return TransactionDecision<Result<ReconciliationReport>>.Rollback(
                Result<ReconciliationReport>.Success(
                    new ReconciliationReport(run, page), query.Actor.CorrelationId));
        }, cancellationToken);
    }

    public Task<Result<ReviewResult>> MarkReviewedAsync(
        MarkReviewedCommand command,
        CancellationToken cancellationToken = default)
    {
        if (TryAuthorizeSupport(command.Actor, out var authError))
        {
            return Task.FromResult(Result<ReviewResult>.Failure(authError, command.Actor.CorrelationId));
        }

        if (command.DiscrepancyId == Guid.Empty || string.IsNullOrWhiteSpace(command.Reason))
        {
            return Task.FromResult(Result<ReviewResult>.Failure(ErrorCode.InvalidInput, command.Actor.CorrelationId));
        }

        if (audit is null)
        {
            return Task.FromResult(Result<ReviewResult>.Failure(
                ErrorCode.TransientInfrastructureError, command.Actor.CorrelationId));
        }

        var reviewerId = command.Actor.AccountId!.Value;
        var reason = command.Reason.Trim();

        return coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var existing = await repository.GetDiscrepancyByIdAsync(command.DiscrepancyId, tx, ct, forUpdate: true);
            if (existing is null)
            {
                return TransactionDecision<Result<ReviewResult>>.Rollback(
                    Result<ReviewResult>.Failure(ErrorCode.NotFound, command.Actor.CorrelationId));
            }

            if (existing.ReviewState == DiscrepancyReviewState.Reviewed)
            {
                return TransactionDecision<Result<ReviewResult>>.Rollback(
                    Result<ReviewResult>.Failure(ErrorCode.InvalidTransition, command.Actor.CorrelationId));
            }

            var reviewedAt = clock.UtcNow;
            var updated = existing with
            {
                ReviewState = DiscrepancyReviewState.Reviewed,
                ReviewerAccountId = reviewerId,
                ReviewReason = reason,
                ReviewedAtUtc = reviewedAt
            };

            if (!await repository.TryMarkDiscrepancyReviewedAsync(updated, tx, ct))
            {
                return TransactionDecision<Result<ReviewResult>>.Rollback(
                    Result<ReviewResult>.Failure(ErrorCode.InvalidTransition, command.Actor.CorrelationId));
            }

            var auditRecord = new AdministrativeAuditRecord(
                new ActorIdentity(reviewerId, command.Actor.Role),
                new AuditTarget("ReconciliationDiscrepancy", command.DiscrepancyId.ToString("D")),
                "DiscrepancyReviewed",
                SnapshotDiscrepancy(existing),
                SnapshotDiscrepancy(updated),
                reason,
                reviewedAt,
                command.Actor.CorrelationId);

            var auditResult = await audit.AppendAdministrativeAsync(auditRecord, tx, ct);
            if (!auditResult.IsSuccess)
            {
                return TransactionDecision<Result<ReviewResult>>.Rollback(
                    Result<ReviewResult>.Failure(
                        auditResult.Error ?? ErrorCode.TransientInfrastructureError,
                        command.Actor.CorrelationId));
            }

            return TransactionDecision<Result<ReviewResult>>.Commit(
                Result<ReviewResult>.Success(
                    new ReviewResult(command.DiscrepancyId, DiscrepancyReviewState.Reviewed, reviewerId, reviewedAt),
                    command.Actor.CorrelationId));
        }, cancellationToken);
    }

    private async Task<Result<(SettlementImportResult Import, List<SettlementRow> Rows)?>> LoadSettlementRowsAsync(
        Guid importId, string correlationId, CancellationToken ct)
    {
        SettlementImportResult? import = null;
        var rows = new List<SettlementRow>();
        string? cursor = null;

        do
        {
            var pageResult = await integration!.GetSettlementAsync(
                new GetSettlementQuery(importId, new PageRequest(SourcePageLimit, cursor)), ct);
            if (!pageResult.IsSuccess || pageResult.Value is null)
            {
                return Result<(SettlementImportResult, List<SettlementRow>)?>.Failure(
                    pageResult.Error ?? ErrorCode.TransientInfrastructureError, correlationId);
            }

            import ??= pageResult.Value.Import;
            rows.AddRange(pageResult.Value.Rows.Items);
            cursor = pageResult.Value.Rows.NextCursor;
        }
        while (!string.IsNullOrWhiteSpace(cursor));

        return Result<(SettlementImportResult, List<SettlementRow>)?>.Success((import!, rows), correlationId);
    }

    private async Task<Result<List<SettlementPaymentView>>> LoadPayLinkPaymentsAsync(
        Guid billerId, DateOnly cairoDay, DateTimeOffset cutoffUtc, string correlationId, CancellationToken ct)
    {
        var list = new List<SettlementPaymentView>();
        string? cursor = null;

        do
        {
            var pageResult = await payments!.ListSettlementPaymentsAsync(
                new SettlementPaymentsQuery(billerId, cairoDay, cutoffUtc, new PageRequest(SourcePageLimit, cursor)), ct);
            if (!pageResult.IsSuccess || pageResult.Value is null)
            {
                return Result<List<SettlementPaymentView>>.Failure(
                    pageResult.Error ?? ErrorCode.TransientInfrastructureError, correlationId);
            }

            list.AddRange(pageResult.Value.Items);
            cursor = pageResult.Value.NextCursor;
        }
        while (!string.IsNullOrWhiteSpace(cursor));

        return Result<List<SettlementPaymentView>>.Success(list, correlationId);
    }

    private static bool TryAuthorizeSupport(ActorContext actor, out ErrorCode error)
    {
        if (actor.Role == ActorRole.Anonymous || actor.AccountId is null || actor.AccountId == Guid.Empty)
        {
            error = ErrorCode.Unauthenticated;
            return true;
        }

        if (actor.Role is not (ActorRole.Support or ActorRole.Administrator or ActorRole.System))
        {
            error = ErrorCode.Forbidden;
            return true;
        }

        error = default;
        return false;
    }

    private static bool TryParseGuidCursor(string? cursor, out Guid? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return true;
        }
        if (Guid.TryParse(cursor, out var value))
        {
            parsed = value;
            return true;
        }
        return false;
    }

    private static string FormatRunCursor(ReconciliationRun run) =>
        $"{run.CompletedAtUtc.ToUniversalTime():O}|{run.RunId:D}";

    private static bool TryParseRunCursor(string? cursor, out (DateTimeOffset CompletedAtUtc, Guid RunId)? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return true;
        }

        var parts = cursor.Split('|', 2);
        if (parts.Length == 2
            && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var completedAt)
            && Guid.TryParse(parts[1], out var runId))
        {
            parsed = (completedAt.ToUniversalTime(), runId);
            return true;
        }

        return false;
    }

    private static AuditPropertySnapshot SnapshotDiscrepancy(DiscrepancyRecord discrepancy) =>
        new(ImmutableDictionary<string, string>.Empty
            .Add("paymentReference", discrepancy.PaymentReference)
            .Add("type", discrepancy.Type.ToString())
            .Add("reviewState", discrepancy.ReviewState.ToString()));
}
