using System.Collections.Immutable;
using System.Globalization;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Fees.Contracts.Commands;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Contracts.Interfaces;
using PayLink.Fees.Contracts.Queries;
using PayLink.Fees.Domain;

namespace PayLink.Fees.Application;

internal sealed class FeesService(
    IFeesRepository repository,
    ITransactionCoordinator coordinator,
    IClock clock,
    FeesOptions options,
    IAuditApi? audit = null) : IFeesApi
{
    public Task<Result<PricingQuote>> CalculateQuoteAsync(
        CalculateQuoteQuery query,
        ITransactionContext? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var correlationId = Guid.NewGuid().ToString("N");
        if (!FeeRuleValidator.IsValid(query.Service) || query.Principal.Amount <= 0)
        {
            return Task.FromResult(Result<PricingQuote>.Failure(ErrorCode.InvalidInput, correlationId));
        }

        return transaction is not null
            ? CalculateInTransactionAsync(query, correlationId, transaction, cancellationToken)
            : coordinator.ExecuteAsync(
                async (tx, ct) => TransactionDecision<Result<PricingQuote>>.Rollback(
                    await CalculateInTransactionAsync(query, correlationId, tx, ct)),
                cancellationToken);
    }

    public Task<Result<long>> GetPricingVersionAsync(
        GetPricingVersionQuery query,
        ITransactionContext? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var correlationId = Guid.NewGuid().ToString("N");
        if (!FeeRuleValidator.IsValid(query.Service))
        {
            return Task.FromResult(Result<long>.Failure(ErrorCode.InvalidInput, correlationId));
        }

        return transaction is not null
            ? GetVersionInTransactionAsync(query.Service, correlationId, transaction, cancellationToken)
            : coordinator.ExecuteAsync(
                async (tx, ct) => TransactionDecision<Result<long>>.Rollback(
                    await GetVersionInTransactionAsync(query.Service, correlationId, tx, ct)),
                cancellationToken);
    }

    public Task<Result<FeeRuleSnapshot>> UpsertFeeRuleAsync(
        UpsertFeeRuleCommand command,
        CancellationToken cancellationToken = default)
    {
        if (TryAuthorizeAdmin(command.Actor, out var authError))
        {
            return Task.FromResult(Result<FeeRuleSnapshot>.Failure(authError, command.Actor.CorrelationId));
        }

        if (command.RuleId == Guid.Empty
            || !FeeRuleValidator.IsValid(command.Service)
            || !FeeRuleValidator.IsValid(command.Rule, out _)
            || command.ExpectedVersion is < 0)
        {
            return Task.FromResult(Result<FeeRuleSnapshot>.Failure(ErrorCode.InvalidInput, command.Actor.CorrelationId));
        }

        if (audit is null)
        {
            return Task.FromResult(Result<FeeRuleSnapshot>.Failure(
                ErrorCode.TransientInfrastructureError, command.Actor.CorrelationId));
        }

        return coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var existing = await repository.GetRuleByIdAsync(command.RuleId, tx, ct, forUpdate: true);
            if (!MatchesExpectedVersion(existing?.Version, command.ExpectedVersion))
            {
                return TransactionDecision<Result<FeeRuleSnapshot>>.Rollback(
                    Result<FeeRuleSnapshot>.Failure(ErrorCode.IdempotencyConflict, command.Actor.CorrelationId));
            }

            if (command.IsActive)
            {
                var activeForService = await repository.GetActiveRuleByServiceAsync(command.Service, tx, ct);
                if (activeForService is not null && activeForService.RuleId != command.RuleId)
                {
                    return TransactionDecision<Result<FeeRuleSnapshot>>.Rollback(
                        Result<FeeRuleSnapshot>.Failure(ErrorCode.IdempotencyConflict, command.Actor.CorrelationId));
                }
            }

            var nextVersion = (existing?.Version ?? 0) + 1;
            var updated = await repository.TryUpsertRuleAsync(
                command.RuleId, command.Service, command.Rule, command.IsActive, existing?.Version, nextVersion, tx, ct);
            if (updated is null)
            {
                return TransactionDecision<Result<FeeRuleSnapshot>>.Rollback(
                    Result<FeeRuleSnapshot>.Failure(ErrorCode.IdempotencyConflict, command.Actor.CorrelationId));
            }

            var auditRecord = new AdministrativeAuditRecord(
                new ActorIdentity(command.Actor.AccountId, command.Actor.Role),
                new AuditTarget("FeeRule", command.RuleId.ToString("D")),
                existing is null ? "FeeRuleCreated" : "FeeRuleUpdated",
                existing is null ? null : SnapshotRule(existing),
                SnapshotRule(updated),
                "Admin fee rule configuration update",
                clock.UtcNow,
                command.Actor.CorrelationId);

            var auditResult = await audit.AppendAdministrativeAsync(auditRecord, tx, ct);
            if (!auditResult.IsSuccess)
            {
                return TransactionDecision<Result<FeeRuleSnapshot>>.Rollback(
                    Result<FeeRuleSnapshot>.Failure(
                        auditResult.Error ?? ErrorCode.TransientInfrastructureError,
                        command.Actor.CorrelationId));
            }

            return TransactionDecision<Result<FeeRuleSnapshot>>.Commit(
                Result<FeeRuleSnapshot>.Success(updated.ToSnapshot(), command.Actor.CorrelationId));
        }, cancellationToken);
    }

    public Task<Result<PromotionSnapshot>> SetPromotionAsync(
        SetPromotionCommand command,
        CancellationToken cancellationToken = default)
    {
        if (TryAuthorizeAdmin(command.Actor, out var authError))
        {
            return Task.FromResult(Result<PromotionSnapshot>.Failure(authError, command.Actor.CorrelationId));
        }

        if (!FeeRuleValidator.IsValid(command, out _))
        {
            return Task.FromResult(Result<PromotionSnapshot>.Failure(ErrorCode.InvalidInput, command.Actor.CorrelationId));
        }

        if (audit is null)
        {
            return Task.FromResult(Result<PromotionSnapshot>.Failure(
                ErrorCode.TransientInfrastructureError, command.Actor.CorrelationId));
        }

        return coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var existing = await repository.GetPromotionByBillerAsync(command.BillerId, tx, ct, forUpdate: true);
            if (!MatchesExpectedVersion(existing?.Version, command.ExpectedVersion))
            {
                return TransactionDecision<Result<PromotionSnapshot>>.Rollback(
                    Result<PromotionSnapshot>.Failure(ErrorCode.IdempotencyConflict, command.Actor.CorrelationId));
            }

            var promotionId = existing?.PromotionId ?? Guid.NewGuid();
            var nextVersion = (existing?.Version ?? 0) + 1;
            var updated = await repository.TryUpsertPromotionAsync(
                promotionId, command.BillerId, command.StartsOn, command.EndsOnInclusive, existing?.Version, nextVersion, tx, ct);
            if (updated is null)
            {
                return TransactionDecision<Result<PromotionSnapshot>>.Rollback(
                    Result<PromotionSnapshot>.Failure(ErrorCode.IdempotencyConflict, command.Actor.CorrelationId));
            }

            var auditRecord = new AdministrativeAuditRecord(
                new ActorIdentity(command.Actor.AccountId, command.Actor.Role),
                new AuditTarget("Promotion", promotionId.ToString("D")),
                existing is null ? "PromotionCreated" : "PromotionUpdated",
                existing is null ? null : SnapshotPromotion(existing),
                SnapshotPromotion(updated),
                "Admin biller promotion update",
                clock.UtcNow,
                command.Actor.CorrelationId);

            var auditResult = await audit.AppendAdministrativeAsync(auditRecord, tx, ct);
            if (!auditResult.IsSuccess)
            {
                return TransactionDecision<Result<PromotionSnapshot>>.Rollback(
                    Result<PromotionSnapshot>.Failure(
                        auditResult.Error ?? ErrorCode.TransientInfrastructureError,
                        command.Actor.CorrelationId));
            }

            return TransactionDecision<Result<PromotionSnapshot>>.Commit(
                Result<PromotionSnapshot>.Success(updated.ToSnapshot(), command.Actor.CorrelationId));
        }, cancellationToken);
    }

    public Task<Result<Page<FeeRuleSnapshot>>> GetFeeRulesAsync(
        GetFeeRulesQuery query,
        CancellationToken cancellationToken = default)
    {
        if (TryAuthorizeAdmin(query.Actor, out var authError))
        {
            return Task.FromResult(Result<Page<FeeRuleSnapshot>>.Failure(authError, query.Actor.CorrelationId));
        }

        if (query.Page.Limit is < 1 or > 100)
        {
            return Task.FromResult(Result<Page<FeeRuleSnapshot>>.Failure(ErrorCode.InvalidInput, query.Actor.CorrelationId));
        }

        Guid? afterRuleId = null;
        if (!string.IsNullOrWhiteSpace(query.Page.Cursor))
        {
            if (!Guid.TryParse(query.Page.Cursor, out var parsed))
            {
                return Task.FromResult(Result<Page<FeeRuleSnapshot>>.Failure(ErrorCode.InvalidInput, query.Actor.CorrelationId));
            }
            afterRuleId = parsed;
        }

        return coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var rows = await repository.ListRulesAsync(
                query.BillerId, query.Service, query.ActiveOnly, afterRuleId, query.Page.Limit + 1, tx, ct);

            var hasMore = rows.Count > query.Page.Limit;
            var items = rows.Take(query.Page.Limit).Select(r => r.ToSnapshot()).ToImmutableArray();
            var nextCursor = hasMore ? items[^1].RuleId.ToString("D") : null;
            var page = new Page<FeeRuleSnapshot>(items, query.Page, nextCursor);
            return TransactionDecision<Result<Page<FeeRuleSnapshot>>>.Rollback(
                Result<Page<FeeRuleSnapshot>>.Success(page, query.Actor.CorrelationId));
        }, cancellationToken);
    }

    private async Task<Result<PricingQuote>> CalculateInTransactionAsync(
        CalculateQuoteQuery query,
        string correlationId,
        ITransactionContext tx,
        CancellationToken ct)
    {
        var rule = await repository.GetActiveRuleByServiceAsync(query.Service, tx, ct);
        if (rule is null)
        {
            return Result<PricingQuote>.Failure(ErrorCode.NotFound, correlationId);
        }

        var promotion = await repository.GetPromotionByBillerAsync(query.Service.BillerId, tx, ct);
        var activePromo = promotion is not null && promotion.IsActiveAt(query.EvaluatedAtUtc) ? promotion : null;
        var pricingVersion = Math.Max(rule.Revision, promotion?.Revision ?? 0);

        var principal = MoneyMath.Round(query.Principal);
        var fee = activePromo is not null
            ? new Money(0m)
            : FeeStrategyResolver.Calculate(rule.Rule, principal);
        var total = new Money(principal.Amount + fee.Amount);

        decimal? agentRate = query.AgentAssisted ? options.DefaultAgentCommissionRate : null;
        Money? agentCommission = query.AgentAssisted
            ? CommissionMath.Calculate(fee, options.DefaultAgentCommissionRate)
            : null;

        return Result<PricingQuote>.Success(new PricingQuote(
            principal,
            fee,
            total,
            agentRate,
            agentCommission,
            rule.RuleId,
            rule.Version,
            activePromo?.PromotionId,
            activePromo?.Version,
            pricingVersion,
            query.EvaluatedAtUtc), correlationId);
    }

    private async Task<Result<long>> GetVersionInTransactionAsync(
        ServiceKey service,
        string correlationId,
        ITransactionContext tx,
        CancellationToken ct)
    {
        var rule = await repository.GetActiveRuleByServiceAsync(service, tx, ct);
        if (rule is null)
        {
            return Result<long>.Failure(ErrorCode.NotFound, correlationId);
        }

        var promotion = await repository.GetPromotionByBillerAsync(service.BillerId, tx, ct);
        return Result<long>.Success(Math.Max(rule.Revision, promotion?.Revision ?? 0), correlationId);
    }

    private static bool TryAuthorizeAdmin(ActorContext actor, out ErrorCode error)
    {
        if (actor.Role == ActorRole.Anonymous || actor.AccountId is null || actor.AccountId == Guid.Empty)
        {
            error = ErrorCode.Unauthenticated;
            return true;
        }

        if (actor.Role is not (ActorRole.Administrator or ActorRole.System))
        {
            error = ErrorCode.Forbidden;
            return true;
        }

        error = default;
        return false;
    }

    private static bool MatchesExpectedVersion(long? currentVersion, long? expectedVersion) =>
        (currentVersion, expectedVersion) switch
        {
            (null, null) => true,
            (null, 0) => true,
            (not null, not null) => currentVersion.Value == expectedVersion.Value,
            _ => false
        };

    private static AuditPropertySnapshot SnapshotRule(StoredFeeRule rule) =>
        new(ImmutableDictionary<string, string>.Empty
            .Add("service", $"{rule.Service.BillerId:D}:{rule.Service.ServiceId:D}")
            .Add("kind", rule.Rule.GetType().Name)
            .Add("isActive", rule.IsActive.ToString())
            .Add("version", rule.Version.ToString(CultureInfo.InvariantCulture)));

    private static AuditPropertySnapshot SnapshotPromotion(StoredPromotion promotion) =>
        new(ImmutableDictionary<string, string>.Empty
            .Add("billerId", promotion.BillerId.ToString("D"))
            .Add("startsOn", promotion.StartsOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Add("endsOnInclusive", promotion.EndsOnInclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Add("version", promotion.Version.ToString(CultureInfo.InvariantCulture)));
}
