using System.Collections.Immutable;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Fraud.Contracts.Commands;
using PayLink.Fraud.Contracts.DTOs;
using PayLink.Fraud.Contracts.Interfaces;
using PayLink.Fraud.Contracts.Queries;
using PayLink.Fraud.Domain;
using PayLink.Fraud.Infrastructure;

namespace PayLink.Fraud.Application;

// Accounts and Audit belong to other parts and may not be registered yet.
internal sealed class FraudService(
    FraudRepository repository,
    ITransactionCoordinator coordinator,
    IClock clock,
    IAccountsApi? accounts = null,
    IAuditApi? audit = null) : IFraudApi
{
    public async Task<Result<EligibilityResult>> PreviewEligibilityAsync(
        PreviewEligibilityQuery query, CancellationToken cancellationToken = default)
    {
        var correlation = Guid.NewGuid().ToString("N");
        if (accounts is null)
        {
            return Result<EligibilityResult>.Failure(ErrorCode.TransientInfrastructureError, correlation);
        }

        var system = new ActorContext(null, ActorRole.System, correlation);
        var account = await accounts.GetAccountAsync(
            new GetAccountQuery(system, query.PayerAccountId), null, cancellationToken);
        if (!account.IsSuccess)
        {
            return Result<EligibilityResult>.Failure(account.Error!.Value, correlation);
        }

        return await ReadAsync(async (tx, ct) =>
        {
            var (facts, _) = await LoadAsync(
                query.PayerAccountId, account.Value!.VerificationLevel, query.Principal, query.Total, query.AtUtc, tx, ct);
            var error = EligibilityRule.CreateChain().Evaluate(facts);
            return Result<EligibilityResult>.Success(Describe(facts, error, null), correlation);
        }, cancellationToken);
    }

    public async Task<Result<EligibilityResult>> ValidateAndReserveAsync(
        EligibilityRequest request, ITransactionContext transaction, CancellationToken cancellationToken = default)
    {
        var correlation = Guid.NewGuid().ToString("N");
        await repository.LockPayerAsync(request.PayerAccountId, transaction, cancellationToken);
        var (facts, day) = await LoadAsync(request.PayerAccountId, request.Account.VerificationLevel,
            request.Principal, request.Total, request.AtUtc, transaction, cancellationToken);

        var error = EligibilityRule.CreateChain().Evaluate(facts);
        if (error is not null)
        {
            // Nothing is written: the caller rolls back and records the rejection in T1R.
            return Result<EligibilityResult>.Success(Describe(facts, error, null), correlation);
        }

        var reservation = new Reservation(Guid.NewGuid(), request.PaymentReference, request.PayerAccountId, day,
            request.Total.Amount, facts.Policy!.DailyTotalLimit.Amount, LimitReservationStatus.Reserved,
            facts.Policy.Version);
        await repository.InsertReservationAsync(reservation, transaction, cancellationToken);
        await repository.AddAttemptAsync(
            request.AttemptKey.Value, request.PayerAccountId, request.AtUtc, transaction, cancellationToken);
        return Result<EligibilityResult>.Success(
            Describe(facts with { UsedToday = facts.UsedToday + request.Total.Amount }, null, reservation.Id), correlation);
    }

    public async Task<Result<EligibilityResult>> RecordRejectedAttemptAsync(
        RecordRejectedAttemptCommand command,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        var correlation = Guid.NewGuid().ToString("N");
        var payer = command.PayerAccountId;
        await repository.LockPayerAsync(payer, transaction, cancellationToken);
        var recent = await repository.CountAttemptsAsync(
            payer, command.AtUtc - VelocityPolicy.Window, transaction, cancellationToken);

        // Already-blocked requests are not qualifying attempts.
        if (command.ReasonCode != ErrorCode.AccountBlocked)
        {
            var added = await repository.AddAttemptAsync(
                command.AttemptKey.Value, payer, command.AtUtc, transaction, cancellationToken);
            if (added && command.ReasonCode == ErrorCode.VelocityExceeded && recent >= VelocityPolicy.MaximumAttempts)
            {
                await repository.SetBlockAsync(payer, BlockKind.Automatic, command.AtUtc,
                    command.AtUtc + VelocityPolicy.BlockDuration, "Too many payment attempts.",
                    transaction, cancellationToken);
            }
        }

        var blocks = await repository.GetBlocksAsync(payer, command.AtUtc, transaction, cancellationToken);
        return Result<EligibilityResult>.Success(new EligibilityResult(
            false, command.ReasonCode, new Money(0), null, blocks.AutomaticBlock?.ExpiresAtUtc, 0), correlation);
    }

    public Task<Result<LimitResult>> FinalizeLimitAsync(
        FinalizeLimitCommand command, ITransactionContext transaction, CancellationToken cancellationToken = default) =>
        SettleAsync(command.ReservationId, command.PaymentReference, LimitReservationStatus.Finalized,
            transaction, cancellationToken);

    public Task<Result<LimitResult>> ReleaseLimitAsync(
        ReleaseLimitCommand command, ITransactionContext transaction, CancellationToken cancellationToken = default) =>
        SettleAsync(command.ReservationId, command.PaymentReference, LimitReservationStatus.Released,
            transaction, cancellationToken);

    private async Task<Result<LimitResult>> SettleAsync(
        Guid id, string reference, LimitReservationStatus target, ITransactionContext tx, CancellationToken ct)
    {
        var correlation = Guid.NewGuid().ToString("N");
        var reservation = await repository.GetReservationAsync(id, tx, ct);
        if (reservation is null || reservation.PaymentReference != reference)
        {
            return Result<LimitResult>.Failure(ErrorCode.NotFound, correlation);
        }

        if (reservation.Status != target)
        {
            if (reservation.Status != LimitReservationStatus.Reserved)
            {
                return Result<LimitResult>.Failure(ErrorCode.InvalidTransition, correlation);
            }

            await repository.SetReservationStatusAsync(id, target, tx, ct);
        }

        var used = await repository.GetUsageAsync(reservation.PayerAccountId, reservation.CairoDay, tx, ct);
        return Result<LimitResult>.Success(new LimitResult(id, reference, reservation.CairoDay,
            new Money(Math.Max(0, reservation.DailyLimit - used)), target, reservation.RuleVersion), correlation);
    }

    public Task<Result<BlockSnapshot>> SetSupportBlockAsync(
        SetSupportBlockCommand command, CancellationToken cancellationToken = default) =>
        ChangeBlockAsync(command.Actor, command.AccountId, command.Reason, block: true, cancellationToken);

    public Task<Result<BlockSnapshot>> RemoveSupportBlockAsync(
        RemoveSupportBlockCommand command, CancellationToken cancellationToken = default) =>
        ChangeBlockAsync(command.Actor, command.AccountId, command.Reason, block: false, cancellationToken);

    private async Task<Result<BlockSnapshot>> ChangeBlockAsync(
        ActorContext actor, Guid account, string reason, bool block, CancellationToken cancellationToken)
    {
        if (actor.Role != ActorRole.Support)
        {
            return Result<BlockSnapshot>.Failure(ErrorCode.Forbidden, actor.CorrelationId);
        }

        if (account == Guid.Empty || string.IsNullOrWhiteSpace(reason))
        {
            return Result<BlockSnapshot>.Failure(ErrorCode.InvalidInput, actor.CorrelationId);
        }

        if (audit is null)
        {
            return Result<BlockSnapshot>.Failure(ErrorCode.TransientInfrastructureError, actor.CorrelationId);
        }

        return await coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var now = clock.UtcNow;
            await repository.LockPayerAsync(account, tx, ct);
            var before = await repository.GetBlocksAsync(account, now, tx, ct);
            if (block)
            {
                await repository.SetBlockAsync(account, BlockKind.Support, now, null, reason, tx, ct);
            }
            else
            {
                await repository.RemoveBlockAsync(account, BlockKind.Support, tx, ct);
            }

            var after = await repository.GetBlocksAsync(account, now, tx, ct);
            var written = await audit.AppendAdministrativeAsync(new AdministrativeAuditRecord(
                new ActorIdentity(actor.AccountId, actor.Role), new AuditTarget("Account", account.ToString()),
                block ? "SupportBlockSet" : "SupportBlockRemoved",
                Snapshot("supportBlocked", before.SupportBlock is not null),
                Snapshot("supportBlocked", after.SupportBlock is not null),
                reason, now, actor.CorrelationId), tx, ct);
            return Decide(written.IsSuccess, after, actor.CorrelationId);
        }, cancellationToken);
    }

    public async Task<Result<LimitPolicySnapshot>> GetLimitsAsync(
        GetLimitsQuery query, CancellationToken cancellationToken = default)
    {
        var correlation = query.Actor.CorrelationId;
        if (query.Actor.Role != ActorRole.Administrator)
        {
            return Result<LimitPolicySnapshot>.Failure(ErrorCode.Forbidden, correlation);
        }

        return await ReadAsync(async (tx, ct) =>
        {
            var policy = await repository.GetPolicyAsync(query.Level, tx, ct);
            return policy is null
                ? Result<LimitPolicySnapshot>.Failure(ErrorCode.NotFound, correlation)
                : Result<LimitPolicySnapshot>.Success(policy, correlation);
        }, cancellationToken);
    }

    public async Task<Result<LimitPolicySnapshot>> UpdateLimitPolicyAsync(
        UpdateLimitPolicyCommand command, CancellationToken cancellationToken = default)
    {
        var actor = command.Actor;
        if (actor.Role != ActorRole.Administrator)
        {
            return Result<LimitPolicySnapshot>.Failure(ErrorCode.Forbidden, actor.CorrelationId);
        }

        if (command.MinimumPrincipal.Amount <= 0 || command.MaximumPrincipal.Amount < command.MinimumPrincipal.Amount
            || command.DailyTotalLimit.Amount <= 0)
        {
            return Result<LimitPolicySnapshot>.Failure(ErrorCode.InvalidInput, actor.CorrelationId);
        }

        if (audit is null)
        {
            return Result<LimitPolicySnapshot>.Failure(ErrorCode.TransientInfrastructureError, actor.CorrelationId);
        }

        return await coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var before = await repository.GetPolicyAsync(command.Level, tx, ct);
            var after = new LimitPolicySnapshot(command.Level, command.MinimumPrincipal, command.MaximumPrincipal,
                command.DailyTotalLimit, command.ExpectedVersion + 1);
            if (before is null || !await repository.UpdatePolicyAsync(after, command.ExpectedVersion, tx, ct))
            {
                var error = before is null ? ErrorCode.NotFound : ErrorCode.IdempotencyConflict;
                return TransactionDecision<Result<LimitPolicySnapshot>>.Rollback(
                    Result<LimitPolicySnapshot>.Failure(error, actor.CorrelationId));
            }

            var written = await audit.AppendAdministrativeAsync(new AdministrativeAuditRecord(
                new ActorIdentity(actor.AccountId, actor.Role), new AuditTarget("LimitPolicy", command.Level.ToString()),
                "LimitPolicyUpdated", Snapshot("daily", before.DailyTotalLimit.Amount),
                Snapshot("daily", after.DailyTotalLimit.Amount), "Administrator limit change.", clock.UtcNow,
                actor.CorrelationId), tx, ct);
            return Decide(written.IsSuccess, after, actor.CorrelationId);
        }, cancellationToken);
    }

    private async Task<(EligibilityFacts Facts, DateOnly Day)> LoadAsync(
        Guid payer, VerificationLevel level, Money principal, Money total, DateTimeOffset at,
        ITransactionContext tx, CancellationToken ct)
    {
        var day = CairoTime.Day(at);
        return (new EligibilityFacts(
            await repository.GetBlocksAsync(payer, at, tx, ct),
            await repository.CountAttemptsAsync(payer, at - VelocityPolicy.Window, tx, ct),
            await repository.GetPolicyAsync(level, tx, ct),
            await repository.GetUsageAsync(payer, day, tx, ct),
            principal,
            total), day);
    }

    private static EligibilityResult Describe(EligibilityFacts facts, ErrorCode? error, Guid? reservation) =>
        new(error is null, error,
            new Money(Math.Max(0, (facts.Policy?.DailyTotalLimit.Amount ?? 0) - facts.UsedToday)), reservation,
            facts.Blocks.AutomaticBlock?.ExpiresAtUtc, facts.Policy?.Version ?? 0);

    private Task<T> ReadAsync<T>(Func<ITransactionContext, CancellationToken, Task<T>> read, CancellationToken ct) =>
        coordinator.ExecuteAsync(
            async (tx, token) => TransactionDecision<T>.Rollback(await read(tx, token)), ct);

    private static TransactionDecision<Result<T>> Decide<T>(bool success, T value, string correlation) => success
        ? TransactionDecision<Result<T>>.Commit(Result<T>.Success(value, correlation))
        : TransactionDecision<Result<T>>.Rollback(
            Result<T>.Failure(ErrorCode.TransientInfrastructureError, correlation));

    private static AuditPropertySnapshot Snapshot(string key, object value) =>
        new(ImmutableDictionary<string, string>.Empty.Add(
            key, Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!));
}
