using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using PayLink.AccountsWallet.Contracts.Commands;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Contracts.Events;
using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.AccountsWallet.Domain;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.AccountsWallet.Application;

internal sealed class AccountsWalletService(
    IAccountsWalletRepository repository,
    ITransactionCoordinator coordinator,
    IEventPublisher events,
    IAuditApi audit,
    IClock clock,
    IDataProtectionProvider dataProtection) : IAccountsApi, IWalletApi
{
    private static readonly Lazy<TimeZoneInfo> CairoTimeZone = new(ResolveCairoTimeZone);
    private readonly IDataProtector mobileCodeProtector =
        dataProtection.CreateProtector("PayLink.AccountsWallet.MobileVerificationV1");

    public Task<Result<AccountRegistration>> RegisterCustomerAsync(
        RegisterCustomerCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var correlationId = NewCorrelationId();
        if (!IsValidRegistration(command.Name, command.MobileNumber, command.Password))
        {
            return Task.FromResult(Failure<AccountRegistration>(ErrorCode.InvalidInput, correlationId));
        }

        var now = clock.UtcNow;
        var challengeId = Guid.NewGuid();
        var code = CreateMobileCode();
        var account = new AccountRecord(
            Guid.NewGuid(),
            ActorRole.Customer,
            command.Name.Trim(),
            command.MobileNumber.Trim(),
            PasswordDigest.Create(command.Password),
            false,
            false,
            VerificationLevel.Unverified,
            false,
            0m,
            null,
            null,
            PasswordDigest.Create(code),
            now.Add(AccountLimits.MobileCodeLifetime),
            0,
            1,
            now);

        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var inserted = await repository.CreateAccountAsync(account, Guid.NewGuid(), transaction, ct);
            if (!inserted)
            {
                return TransactionDecision<Result<AccountRegistration>>.Rollback(
                    Failure<AccountRegistration>(ErrorCode.InvalidInput, correlationId));
            }

            await EnqueueMobileVerificationAsync(
                challengeId, account, code, correlationId, transaction, ct);
            return TransactionDecision<Result<AccountRegistration>>.Commit(
                Result<AccountRegistration>.Success(
                    new AccountRegistration(account.AccountId, account.VerificationLevel, account.MobileVerified),
                    correlationId));
        }, cancellationToken);
    }

    public Task<Result<VerificationResult>> VerifyMobileAsync(
        VerifyMobileCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var correlationId = command.AccountId.ToString("N");
        if (command.AccountId == Guid.Empty || string.IsNullOrWhiteSpace(command.Code))
        {
            return Task.FromResult(Failure<VerificationResult>(ErrorCode.InvalidInput, correlationId));
        }

        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var account = await repository.GetAccountAsync(command.AccountId, transaction, ct);
            if (account is null)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.NotFound, correlationId));
            }

            if (account.MobileVerified)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Result<VerificationResult>.Success(
                        new VerificationResult(account.AccountId, account.VerificationLevel, true, null, null, null),
                        correlationId));
            }

            if (account.MobileCodeHash is null
                || account.MobileCodeExpiresAtUtc is null
                || account.MobileCodeExpiresAtUtc <= clock.UtcNow)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.InvalidInput, correlationId));
            }

            if (account.MobileCodeAttempts >= AccountLimits.MaximumMobileCodeAttempts
                || !PasswordDigest.Verify(command.Code, account.MobileCodeHash))
            {
                await repository.IncrementMobileCodeAttemptsAsync(command.AccountId, transaction, ct);
                return TransactionDecision<Result<VerificationResult>>.Commit(
                    Failure<VerificationResult>(ErrorCode.InvalidInput, correlationId));
            }

            var verified = await repository.CompleteMobileVerificationAsync(
                command.AccountId, clock.UtcNow, transaction, ct);
            if (verified is null)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.InvalidInput, correlationId));
            }

            return TransactionDecision<Result<VerificationResult>>.Commit(
                Result<VerificationResult>.Success(
                    new VerificationResult(
                        verified.AccountId, verified.VerificationLevel, true, null, null, null),
                    correlationId));
        }, cancellationToken);
    }

    public Task<Result<VerificationResult>> ResendCodeAsync(
        ResendCodeCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var correlationId = command.AccountId.ToString("N");
        if (command.AccountId == Guid.Empty)
        {
            return Task.FromResult(Failure<VerificationResult>(ErrorCode.InvalidInput, correlationId));
        }

        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var account = await repository.GetAccountAsync(command.AccountId, transaction, ct);
            if (account is null)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.NotFound, correlationId));
            }
            if (account.Role != ActorRole.Customer || account.MobileVerified)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.InvalidTransition, correlationId));
            }

            var now = clock.UtcNow;
            var challengeId = Guid.NewGuid();
            var code = CreateMobileCode();
            await repository.UpdateMobileChallengeAsync(
                account.AccountId,
                PasswordDigest.Create(code),
                now.Add(AccountLimits.MobileCodeLifetime),
                transaction,
                ct);
            await EnqueueMobileVerificationAsync(
                challengeId, account, code, correlationId, transaction, ct);

            return TransactionDecision<Result<VerificationResult>>.Commit(
                Result<VerificationResult>.Success(
                    new VerificationResult(
                        account.AccountId,
                        account.VerificationLevel,
                        false,
                        challengeId,
                        VerificationRequestStatus.Pending,
                        null),
                    correlationId));
        }, cancellationToken);
    }

    public Task<Result<AuthSession>> LoginAsync(
        LoginCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        const string correlationId = "accounts-login";
        if (string.IsNullOrWhiteSpace(command.MobileNumber) || string.IsNullOrEmpty(command.Password))
        {
            return Task.FromResult(Failure<AuthSession>(ErrorCode.InvalidInput, correlationId));
        }

        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var account = await repository.GetAccountByMobileAsync(command.MobileNumber.Trim(), transaction, ct);
            if (account is null
                || !PasswordDigest.Verify(command.Password, account.PasswordHash)
                || !account.IsActive
                || account.IsBlocked)
            {
                return TransactionDecision<Result<AuthSession>>.Rollback(
                    Failure<AuthSession>(ErrorCode.Unauthenticated, correlationId));
            }

            var token = PasswordDigest.CreateToken();
            var expiresAtUtc = clock.UtcNow.Add(AccountLimits.AccessTokenLifetime);
            await repository.InsertAccessSessionAsync(
                PasswordDigest.HashToken(token),
                account.AccountId,
                expiresAtUtc,
                clock.UtcNow,
                transaction,
                ct);
            return TransactionDecision<Result<AuthSession>>.Commit(
                Result<AuthSession>.Success(new AuthSession(token, expiresAtUtc, account.Role), correlationId));
        }, cancellationToken);
    }

    public Task<Result<VerificationResult>> RequestVerificationAsync(
        RequestVerificationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var correlationId = CorrelationId(command.Actor);
        if (command.AccountId == Guid.Empty
            || string.IsNullOrWhiteSpace(command.ProtectedDocumentReference)
            || command.Actor.Role is not (ActorRole.Customer or ActorRole.Agent)
            || command.Actor.AccountId != command.AccountId)
        {
            return Task.FromResult(Failure<VerificationResult>(ErrorCode.InvalidInput, correlationId));
        }

        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var account = await repository.GetAccountAsync(command.AccountId, transaction, ct);
            if (account is null)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.NotFound, correlationId));
            }
            if (!account.IsActive || account.IsBlocked)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.AccountBlocked, correlationId));
            }
            if (account.VerificationLevel == VerificationLevel.Verified)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.InvalidTransition, correlationId));
            }

            var pending = await repository.GetPendingVerificationRequestAsync(account.AccountId, transaction, ct);
            if (pending is not null)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Result<VerificationResult>.Success(
                        new VerificationResult(
                            account.AccountId,
                            account.VerificationLevel,
                            account.MobileVerified,
                            pending.VerificationRequestId,
                            pending.Status,
                            pending.Reason),
                        correlationId));
            }

            var request = new VerificationRequestRecord(
                Guid.NewGuid(),
                account.AccountId,
                command.ProtectedDocumentReference,
                VerificationRequestStatus.Pending,
                null,
                clock.UtcNow);
            await repository.CreateVerificationRequestAsync(request, transaction, ct);
            await events.EnqueueAsync(
                new EventEnvelope<VerificationRequestedV1>(
                    new EventMetadata(
                        request.VerificationRequestId,
                        nameof(VerificationRequestedV1),
                        1,
                        request.CreatedAtUtc,
                        "accounts_wallet",
                        correlationId,
                        AggregateReference: account.AccountId.ToString("N"),
                        AggregateVersion: account.Version),
                    new VerificationRequestedV1(
                        request.VerificationRequestId,
                        account.MobileNumber,
                        command.ProtectedDocumentReference)),
                transaction,
                ct);

            return TransactionDecision<Result<VerificationResult>>.Commit(
                Result<VerificationResult>.Success(
                    new VerificationResult(
                        account.AccountId,
                        account.VerificationLevel,
                        account.MobileVerified,
                        request.VerificationRequestId,
                        request.Status,
                        null),
                    correlationId));
        }, cancellationToken);
    }

    public Task<Result<VerificationResult>> ReviewVerificationAsync(
        ReviewVerificationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var correlationId = CorrelationId(command.Actor);
        if (command.VerificationRequestId == Guid.Empty
            || string.IsNullOrWhiteSpace(command.Reason)
            || !IsAdministrator(command.Actor))
        {
            return Task.FromResult(Failure<VerificationResult>(
                IsAdministrator(command.Actor) ? ErrorCode.InvalidInput : ErrorCode.Forbidden,
                correlationId));
        }

        var status = command.Decision switch
        {
            VerificationDecision.Approve => VerificationRequestStatus.Approved,
            VerificationDecision.Reject => VerificationRequestStatus.Rejected,
            _ => (VerificationRequestStatus?)null
        };
        if (status is null)
        {
            return Task.FromResult(Failure<VerificationResult>(ErrorCode.InvalidInput, correlationId));
        }

        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var request = await repository.GetVerificationRequestAsync(
                command.VerificationRequestId, transaction, ct);
            if (request is null)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.NotFound, correlationId));
            }
            if (request.Status != VerificationRequestStatus.Pending)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.InvalidTransition, correlationId));
            }

            var before = await repository.GetAccountAsync(request.AccountId, transaction, ct);
            if (before is null)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.NotFound, correlationId));
            }
            var reviewed = await repository.CompleteVerificationReviewAsync(
                request with { Status = status.Value, Reason = command.Reason.Trim() },
                ToActorIdentity(command.Actor),
                clock.UtcNow,
                transaction,
                ct);
            if (reviewed is null)
            {
                return TransactionDecision<Result<VerificationResult>>.Rollback(
                    Failure<VerificationResult>(ErrorCode.InvalidTransition, correlationId));
            }

            await AppendAdministrativeAuditAsync(
                command.Actor,
                request.AccountId,
                status == VerificationRequestStatus.Approved
                    ? "VerificationApproved"
                    : "VerificationRejected",
                AccountAuditSnapshot(before, request.Status),
                AccountAuditSnapshot(reviewed, status.Value),
                command.Reason.Trim(),
                transaction,
                ct);
            return TransactionDecision<Result<VerificationResult>>.Commit(
                Result<VerificationResult>.Success(
                    new VerificationResult(
                        reviewed.AccountId,
                        reviewed.VerificationLevel,
                        reviewed.MobileVerified,
                        request.VerificationRequestId,
                        status,
                        command.Reason.Trim()),
                    correlationId));
        }, cancellationToken);
    }

    public Task<Result<AccountSnapshot>> GetAccountAsync(
        GetAccountQuery query,
        ITransactionContext? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var correlationId = CorrelationId(query.Actor);
        if (query.AccountId == Guid.Empty)
        {
            return Task.FromResult(Failure<AccountSnapshot>(ErrorCode.InvalidInput, correlationId));
        }
        if (transaction is not null)
        {
            return GetAccountCoreAsync(query, transaction, cancellationToken);
        }

        return coordinator.ExecuteAsync(async (tx, ct) =>
            TransactionDecision<Result<AccountSnapshot>>.Rollback(
                await GetAccountCoreAsync(query, tx, ct)), cancellationToken);
    }

    public Task<Result<WalletSnapshot>> GetWalletBalanceAsync(
        WalletBalanceQuery query,
        ITransactionContext? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var correlationId = CorrelationId(query.Actor);
        if ((query.AccountId is null) == (query.WalletId is null)
            || query.AccountId == Guid.Empty
            || query.WalletId == Guid.Empty)
        {
            return Task.FromResult(Failure<WalletSnapshot>(ErrorCode.InvalidInput, correlationId));
        }

        if (transaction is not null)
        {
            return GetWalletBalanceCoreAsync(query, transaction, cancellationToken);
        }

        return coordinator.ExecuteAsync(async (tx, ct) =>
            TransactionDecision<Result<WalletSnapshot>>.Rollback(
                await GetWalletBalanceCoreAsync(query, tx, ct)), cancellationToken);
    }

    public Task<Result<Page<MovementView>>> GetWalletHistoryAsync(
        WalletHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var correlationId = CorrelationId(query.Actor);
        if (query.WalletId == Guid.Empty
            || query.Page.Limit is < 1 or > 100
            || !MovementHistoryCursorCodec.TryDecode(query.Page.Cursor, out _))
        {
            return Task.FromResult(Failure<Page<MovementView>>(ErrorCode.InvalidInput, correlationId));
        }

        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var wallet = await repository.GetWalletAsync(query.WalletId, transaction, ct);
            if (wallet is null)
            {
                return TransactionDecision<Result<Page<MovementView>>>.Rollback(
                    Failure<Page<MovementView>>(ErrorCode.NotFound, correlationId));
            }
            if (!CanViewWallet(query.Actor, wallet))
            {
                return TransactionDecision<Result<Page<MovementView>>>.Rollback(
                    Failure<Page<MovementView>>(ErrorCode.Forbidden, correlationId));
            }

            var page = await repository.GetWalletHistoryAsync(
                query.WalletId, query.Page, transaction, ct);
            return TransactionDecision<Result<Page<MovementView>>>.Rollback(
                Result<Page<MovementView>>.Success(page, correlationId));
        }, cancellationToken);
    }

    public Task<Result<TopUpResult>> TopUpCustomerAsync(
        TopUpCustomerCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var correlationId = CorrelationId(command.Actor);
        if (!IsValidOperationKey(command.OperationKey)
            || command.AgentId == Guid.Empty
            || command.CustomerId == Guid.Empty
            || command.Amount.Amount <= 0m
            || command.Actor.Role != ActorRole.Agent
            || command.Actor.AccountId != command.AgentId)
        {
            return Task.FromResult(Failure<TopUpResult>(
                command.Actor.Role == ActorRole.Agent ? ErrorCode.InvalidInput : ErrorCode.Forbidden,
                correlationId));
        }

        var operationKey = command.OperationKey.Value;
        var requestHash = HashRequest(new { command.AgentId, command.CustomerId, command.Amount.Amount });
        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var previous = await FindOperationResultAsync<TopUpResult>(
                operationKey, "TopUpCustomer", requestHash, correlationId, transaction, ct);
            if (previous is not null)
            {
                return TransactionDecision<Result<TopUpResult>>.Rollback(previous);
            }

            var agentWallet = await repository.GetWalletByOwnerAsync(command.AgentId, transaction, ct);
            var customerWallet = await repository.GetWalletByOwnerAsync(command.CustomerId, transaction, ct);
            if (agentWallet is null || customerWallet is null)
            {
                return TransactionDecision<Result<TopUpResult>>.Rollback(
                    Failure<TopUpResult>(ErrorCode.NotFound, correlationId));
            }

            var locked = await repository.LockWalletsAsync(
                [agentWallet.WalletId, customerWallet.WalletId], transaction, ct);
            var lockedWallets = locked.ToDictionary(wallet => wallet.WalletId);
            if (!lockedWallets.TryGetValue(agentWallet.WalletId, out agentWallet)
                || !lockedWallets.TryGetValue(customerWallet.WalletId, out customerWallet))
            {
                return TransactionDecision<Result<TopUpResult>>.Rollback(
                    Failure<TopUpResult>(ErrorCode.NotFound, correlationId));
            }
            var agent = await repository.GetAccountAsync(command.AgentId, transaction, ct);
            var customer = await repository.GetAccountAsync(command.CustomerId, transaction, ct);
            if (agent?.Role != ActorRole.Agent || customer?.Role != ActorRole.Customer)
            {
                return TransactionDecision<Result<TopUpResult>>.Rollback(
                    Failure<TopUpResult>(ErrorCode.InvalidInput, correlationId));
            }
            if (!IsSpendable(agent) || !IsSpendable(customer))
            {
                return TransactionDecision<Result<TopUpResult>>.Rollback(
                    Failure<TopUpResult>(ErrorCode.AccountBlocked, correlationId));
            }

            var agentSnapshot = await repository.GetWalletSnapshotAsync(agentWallet.WalletId, transaction, ct)
                ?? throw new InvalidOperationException("The locked agent wallet is missing.");
            if (agentSnapshot.Available.Amount < command.Amount.Amount)
            {
                return TransactionDecision<Result<TopUpResult>>.Rollback(
                    Failure<TopUpResult>(ErrorCode.InsufficientFunds, correlationId));
            }

            var transactionId = Guid.NewGuid();
            var operation = await StartOperationAsync<TopUpResult>(
                operationKey, "TopUpCustomer", requestHash, transactionId, correlationId, transaction, ct);
            if (operation is not null)
            {
                return TransactionDecision<Result<TopUpResult>>.Rollback(operation);
            }

            var transfer = CreateTransfer(
                null,
                WalletAccount(agentWallet.WalletId, FinancialAccountType.WalletAvailable),
                agentWallet.WalletId,
                WalletAccount(customerWallet.WalletId, FinancialAccountType.WalletAvailable),
                customerWallet.WalletId,
                command.Amount.Amount,
                "Customer wallet top-up",
                clock.UtcNow,
                command.Actor,
                "TopUp");
            await repository.InsertTransfersAsync(
                transactionId, operationKey, [transfer], transaction, ct);
            await AppendFinancialAuditAsync(transactionId, transfer, transaction, ct);
            var customerAfter = await repository.GetWalletSnapshotAsync(customerWallet.WalletId, transaction, ct)
                ?? throw new InvalidOperationException("The customer wallet disappeared after top-up.");
            var result = new TopUpResult(transactionId, customerAfter);
            await CompleteOperationAsync(operationKey, result, transaction, ct);
            return TransactionDecision<Result<TopUpResult>>.Commit(
                Result<TopUpResult>.Success(result, correlationId));
        }, cancellationToken);
    }

    public Task<Result<MovementResult>> FundAgentSimulationAsync(
        FundAgentSimulationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var correlationId = CorrelationId(command.Actor);
        if (!IsValidOperationKey(command.OperationKey)
            || command.AgentId == Guid.Empty
            || command.Amount.Amount <= 0m
            || !IsAdministrator(command.Actor))
        {
            return Task.FromResult(Failure<MovementResult>(
                IsAdministrator(command.Actor) ? ErrorCode.InvalidInput : ErrorCode.Forbidden,
                correlationId));
        }

        var operationKey = command.OperationKey.Value;
        var requestHash = HashRequest(new { command.AgentId, command.Amount.Amount });
        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var previous = await FindOperationResultAsync<MovementResult>(
                operationKey, "FundAgentSimulation", requestHash, correlationId, transaction, ct);
            if (previous is not null)
            {
                return TransactionDecision<Result<MovementResult>>.Rollback(previous);
            }

            var wallet = await repository.GetWalletByOwnerAsync(command.AgentId, transaction, ct);
            if (wallet is null)
            {
                return TransactionDecision<Result<MovementResult>>.Rollback(
                    Failure<MovementResult>(ErrorCode.NotFound, correlationId));
            }
            var locked = await repository.LockWalletsAsync([wallet.WalletId], transaction, ct);
            if (locked.Count == 0)
            {
                return TransactionDecision<Result<MovementResult>>.Rollback(
                    Failure<MovementResult>(ErrorCode.NotFound, correlationId));
            }
            wallet = locked[0];
            var agent = await repository.GetAccountAsync(command.AgentId, transaction, ct);
            if (agent?.Role != ActorRole.Agent)
            {
                return TransactionDecision<Result<MovementResult>>.Rollback(
                    Failure<MovementResult>(ErrorCode.InvalidInput, correlationId));
            }
            if (!IsSpendable(agent))
            {
                return TransactionDecision<Result<MovementResult>>.Rollback(
                    Failure<MovementResult>(ErrorCode.AccountBlocked, correlationId));
            }

            var transactionId = Guid.NewGuid();
            var operation = await StartOperationAsync<MovementResult>(
                operationKey, "FundAgentSimulation", requestHash, transactionId, correlationId, transaction, ct);
            if (operation is not null)
            {
                return TransactionDecision<Result<MovementResult>>.Rollback(operation);
            }

            var transfer = CreateTransfer(
                null,
                new FinancialAccountReference(SystemFinancialAccounts.FundingClearing,
                    FinancialAccountType.FundingClearing),
                null,
                WalletAccount(wallet.WalletId, FinancialAccountType.WalletAvailable),
                wallet.WalletId,
                command.Amount.Amount,
                "Simulated agent funding",
                clock.UtcNow,
                command.Actor,
                "Funded");
            await repository.InsertTransfersAsync(
                transactionId, operationKey, [transfer], transaction, ct);
            await AppendFinancialAuditAsync(transactionId, transfer, transaction, ct);
            var snapshot = await repository.GetWalletSnapshotAsync(wallet.WalletId, transaction, ct)
                ?? throw new InvalidOperationException("The funded agent wallet disappeared.");
            var result = new MovementResult(
                command.OperationKey,
                transactionId,
                [snapshot]);
            await CompleteOperationAsync(operationKey, result, transaction, ct);
            return TransactionDecision<Result<MovementResult>>.Commit(
                Result<MovementResult>.Success(result, correlationId));
        }, cancellationToken);
    }

    public async Task<Result<HoldResult>> ReserveFundsAsync(
        HoldRequest request,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(transaction);
        var correlationId = CorrelationId(request.Actor);
        if (!IsValidOperationKey(request.OperationKey)
            || string.IsNullOrWhiteSpace(request.PaymentReference)
            || request.WalletId == Guid.Empty
            || request.Total.Amount is < AccountLimits.MinimumPayment or > AccountLimits.MaximumPayment)
        {
            return Failure<HoldResult>(ErrorCode.InvalidInput, correlationId);
        }
        if (!CanInitiatePayment(request.Actor))
        {
            return Failure<HoldResult>(ErrorCode.Forbidden, correlationId);
        }

        var operationKey = request.OperationKey.Value;
        var requestHash = HashRequest(new
        {
            request.PaymentReference,
            request.WalletId,
            request.Total.Amount
        });
        var previous = await FindOperationResultAsync<HoldResult>(
            operationKey, "ReserveFunds", requestHash, correlationId, transaction, cancellationToken);
        if (previous is not null)
        {
            return previous;
        }

        var initialWallet = await repository.GetWalletAsync(request.WalletId, transaction, cancellationToken);
        if (initialWallet is null)
        {
            return Failure<HoldResult>(ErrorCode.NotFound, correlationId);
        }
        var locked = await repository.LockWalletsAsync([request.WalletId], transaction, cancellationToken);
        if (locked.Count == 0)
        {
            return Failure<HoldResult>(ErrorCode.NotFound, correlationId);
        }
        var wallet = locked[0];
        var account = await repository.GetAccountAsync(wallet.OwnerAccountId, transaction, cancellationToken);
        if (account is null)
        {
            return Failure<HoldResult>(ErrorCode.NotFound, correlationId);
        }
        if (!CanUseWallet(request.Actor, account))
        {
            return Failure<HoldResult>(ErrorCode.Forbidden, correlationId);
        }
        if (!IsSpendable(account))
        {
            return Failure<HoldResult>(ErrorCode.AccountBlocked, correlationId);
        }
        if (await repository.GetHoldByPaymentReferenceAsync(
                request.PaymentReference, transaction, cancellationToken) is not null)
        {
            return Failure<HoldResult>(ErrorCode.IdempotencyConflict, correlationId);
        }

        var balance = await repository.GetWalletSnapshotAsync(wallet.WalletId, transaction, cancellationToken)
            ?? throw new InvalidOperationException("The locked wallet is missing.");
        if (balance.Available.Amount < request.Total.Amount)
        {
            return Failure<HoldResult>(ErrorCode.InsufficientFunds, correlationId);
        }
        var (dayStart, dayEnd) = GetCairoDayBounds(clock.UtcNow);
        var usedToday = await repository.GetDailyUsageAsync(
            wallet.WalletId, dayStart, dayEnd, transaction, cancellationToken);
        if (usedToday + request.Total.Amount > account.DailyLimit)
        {
            return Failure<HoldResult>(ErrorCode.LimitExceeded, correlationId);
        }

        var transactionId = Guid.NewGuid();
        var operation = await StartOperationAsync<HoldResult>(
            operationKey,
            "ReserveFunds",
            requestHash,
            transactionId,
            correlationId,
            transaction,
            cancellationToken);
        if (operation is not null)
        {
            return operation;
        }

        var now = clock.UtcNow;
        var hold = new HoldRecord(
            Guid.NewGuid(),
            request.PaymentReference,
            wallet.WalletId,
            request.Total.Amount,
            HoldStatus.Held,
            now,
            1,
            operationKey);
        await repository.CreateHoldAsync(hold, transaction, cancellationToken);

        var transfer = CreateTransfer(
            request.PaymentReference,
            WalletAccount(wallet.WalletId, FinancialAccountType.WalletAvailable),
            wallet.WalletId,
            WalletAccount(wallet.WalletId, FinancialAccountType.WalletHeld),
            wallet.WalletId,
            request.Total.Amount,
            "Hold funds for payment",
            now,
            request.Actor,
            HoldStatus.Held.ToString());
        await repository.InsertTransfersAsync(
            transactionId, operationKey, [transfer], transaction, cancellationToken);
        await AppendFinancialAuditAsync(transactionId, transfer, transaction, cancellationToken);
        var after = await repository.GetWalletSnapshotAsync(wallet.WalletId, transaction, cancellationToken)
            ?? throw new InvalidOperationException("The reserved wallet disappeared.");
        var result = new HoldResult(hold.HoldId, new Money(hold.Amount), after);
        await CompleteOperationAsync(operationKey, result, transaction, cancellationToken);
        return Result<HoldResult>.Success(result, correlationId);
    }

    public async Task<Result<MovementResult>> CaptureFundsAsync(
        CaptureRequest request,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(transaction);
        var correlationId = CorrelationId(request.Actor);
        var commissionAmount = request.Commission?.Amount.Amount ?? 0m;
        if (!IsValidOperationKey(request.OperationKey)
            || request.HoldId == Guid.Empty
            || request.BillerId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.PaymentReference)
            || request.Principal.Amount + request.Fee.Amount <= 0m
            || commissionAmount < 0m
            || commissionAmount > request.Fee.Amount)
        {
            return Failure<MovementResult>(ErrorCode.InvalidInput, correlationId);
        }
        if (!CanInitiatePayment(request.Actor))
        {
            return Failure<MovementResult>(ErrorCode.Forbidden, correlationId);
        }

        var operationKey = request.OperationKey.Value;
        var requestHash = HashRequest(new
        {
            request.HoldId,
            request.PaymentReference,
            request.BillerId,
            Principal = request.Principal.Amount,
            Fee = request.Fee.Amount,
            CommissionWallet = commissionAmount > 0m ? request.Commission!.AgentWalletId : (Guid?)null,
            CommissionAmount = commissionAmount
        });
        var previous = await FindOperationResultAsync<MovementResult>(
            operationKey, "CaptureFunds", requestHash, correlationId, transaction, cancellationToken);
        if (previous is not null)
        {
            return previous;
        }

        var initialHold = await repository.GetHoldByIdAsync(request.HoldId, transaction, cancellationToken);
        if (initialHold is null)
        {
            return Failure<MovementResult>(ErrorCode.NotFound, correlationId);
        }
        var walletIds = new List<Guid> { initialHold.WalletId };
        WalletRecord? commissionWallet = null;
        if (commissionAmount > 0m)
        {
            if (request.Commission!.AgentWalletId == Guid.Empty)
            {
                return Failure<MovementResult>(ErrorCode.InvalidInput, correlationId);
            }
            commissionWallet = await repository.GetWalletAsync(
                request.Commission.AgentWalletId, transaction, cancellationToken);
            if (commissionWallet is null)
            {
                return Failure<MovementResult>(ErrorCode.NotFound, correlationId);
            }
            walletIds.Add(commissionWallet.WalletId);
        }

        var locked = await repository.LockWalletsAsync(walletIds, transaction, cancellationToken);
        var lockedWallets = locked.ToDictionary(wallet => wallet.WalletId);
        if (!lockedWallets.TryGetValue(initialHold.WalletId, out var payerWallet))
        {
            return Failure<MovementResult>(ErrorCode.NotFound, correlationId);
        }
        if (commissionWallet is not null
            && !lockedWallets.TryGetValue(commissionWallet.WalletId, out commissionWallet))
        {
            return Failure<MovementResult>(ErrorCode.NotFound, correlationId);
        }

        var hold = await repository.GetHoldByIdAsync(request.HoldId, transaction, cancellationToken);
        if (hold is null)
        {
            return Failure<MovementResult>(ErrorCode.NotFound, correlationId);
        }
        if (hold.Status != HoldStatus.Held
            || hold.PaymentReference != request.PaymentReference
            || hold.Amount != request.Principal.Amount + request.Fee.Amount)
        {
            return Failure<MovementResult>(ErrorCode.InvalidTransition, correlationId);
        }

        var payer = await repository.GetAccountAsync(payerWallet.OwnerAccountId, transaction, cancellationToken);
        if (payer is null)
        {
            return Failure<MovementResult>(ErrorCode.NotFound, correlationId);
        }
        if (!CanUseWallet(request.Actor, payer))
        {
            return Failure<MovementResult>(ErrorCode.Forbidden, correlationId);
        }
        if (!IsSpendable(payer))
        {
            return Failure<MovementResult>(ErrorCode.AccountBlocked, correlationId);
        }

        AccountRecord? commissionAgent = null;
        if (commissionAmount > 0m && commissionWallet is not null)
        {
            commissionAgent = await repository.GetAccountAsync(
                commissionWallet.OwnerAccountId, transaction, cancellationToken);
            if (commissionAgent?.Role != ActorRole.Agent)
            {
                return Failure<MovementResult>(ErrorCode.InvalidInput, correlationId);
            }
            if (!IsSpendable(commissionAgent))
            {
                return Failure<MovementResult>(ErrorCode.AccountBlocked, correlationId);
            }
        }

        var transactionId = Guid.NewGuid();
        var operation = await StartOperationAsync<MovementResult>(
            operationKey,
            "CaptureFunds",
            requestHash,
            transactionId,
            correlationId,
            transaction,
            cancellationToken);
        if (operation is not null)
        {
            return operation;
        }

        var now = clock.UtcNow;
        var transfers = new List<LedgerTransfer>(3);
        if (request.Principal.Amount > 0m)
        {
            transfers.Add(CreateTransfer(
                request.PaymentReference,
                WalletAccount(payerWallet.WalletId, FinancialAccountType.WalletHeld),
                payerWallet.WalletId,
                new FinancialAccountReference(request.BillerId, FinancialAccountType.BillerPayable),
                null,
                request.Principal.Amount,
                "Captured bill principal",
                now,
                request.Actor,
                "Captured"));
        }
        if (request.Fee.Amount > 0m)
        {
            transfers.Add(CreateTransfer(
                request.PaymentReference,
                WalletAccount(payerWallet.WalletId, FinancialAccountType.WalletHeld),
                payerWallet.WalletId,
                new FinancialAccountReference(SystemFinancialAccounts.FeeRevenue, FinancialAccountType.FeeRevenue),
                null,
                request.Fee.Amount,
                "Captured payment fee",
                now,
                request.Actor,
                "Captured"));
        }
        if (commissionAmount > 0m && commissionWallet is not null)
        {
            transfers.Add(CreateTransfer(
                request.PaymentReference,
                new FinancialAccountReference(SystemFinancialAccounts.FeeRevenue, FinancialAccountType.FeeRevenue),
                null,
                WalletAccount(commissionWallet.WalletId, FinancialAccountType.WalletAvailable),
                commissionWallet.WalletId,
                commissionAmount,
                "Agent commission credit",
                now,
                request.Actor,
                "CommissionCredited"));
        }

        await repository.InsertTransfersAsync(
            transactionId, operationKey, transfers, transaction, cancellationToken);
        if (!await repository.SetHoldStatusAsync(
                request.HoldId, HoldStatus.Held, HoldStatus.Captured, transaction, cancellationToken))
        {
            throw new InvalidOperationException("The locked payment hold changed during capture.");
        }
        foreach (var transfer in transfers)
        {
            await AppendFinancialAuditAsync(transactionId, transfer, transaction, cancellationToken);
        }

        var affectedWalletIds = commissionWallet is null
            ? new[] { payerWallet.WalletId }
            : new[] { payerWallet.WalletId, commissionWallet.WalletId };
        var snapshots = await GetSnapshotsAsync(affectedWalletIds, transaction, cancellationToken);
        var result = new MovementResult(request.OperationKey, transactionId, snapshots);
        await CompleteOperationAsync(operationKey, result, transaction, cancellationToken);
        return Result<MovementResult>.Success(result, correlationId);
    }

    public async Task<Result<MovementResult>> ReleaseFundsAsync(
        ReleaseFundsRequest request,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(transaction);
        var correlationId = CorrelationId(request.Actor);
        if (!IsValidOperationKey(request.OperationKey)
            || request.HoldId == Guid.Empty
            || request.FailureEvidenceId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.PaymentReference))
        {
            return Failure<MovementResult>(ErrorCode.InvalidInput, correlationId);
        }
        if (!CanInitiatePayment(request.Actor))
        {
            return Failure<MovementResult>(ErrorCode.Forbidden, correlationId);
        }

        var operationKey = request.OperationKey.Value;
        var requestHash = HashRequest(new
        {
            request.HoldId,
            request.PaymentReference,
            request.FailureEvidenceId
        });
        var previous = await FindOperationResultAsync<MovementResult>(
            operationKey, "ReleaseFunds", requestHash, correlationId, transaction, cancellationToken);
        if (previous is not null)
        {
            return previous;
        }

        var initialHold = await repository.GetHoldByIdAsync(request.HoldId, transaction, cancellationToken);
        if (initialHold is null)
        {
            return Failure<MovementResult>(ErrorCode.NotFound, correlationId);
        }
        var locked = await repository.LockWalletsAsync(
            [initialHold.WalletId], transaction, cancellationToken);
        if (locked.Count == 0)
        {
            return Failure<MovementResult>(ErrorCode.NotFound, correlationId);
        }
        var wallet = locked[0];
        var hold = await repository.GetHoldByIdAsync(request.HoldId, transaction, cancellationToken);
        if (hold is null)
        {
            return Failure<MovementResult>(ErrorCode.NotFound, correlationId);
        }
        if (hold.Status != HoldStatus.Held || hold.PaymentReference != request.PaymentReference)
        {
            return Failure<MovementResult>(ErrorCode.InvalidTransition, correlationId);
        }
        var account = await repository.GetAccountAsync(wallet.OwnerAccountId, transaction, cancellationToken);
        if (account is null)
        {
            return Failure<MovementResult>(ErrorCode.NotFound, correlationId);
        }
        if (!CanUseWallet(request.Actor, account))
        {
            return Failure<MovementResult>(ErrorCode.Forbidden, correlationId);
        }

        var transactionId = Guid.NewGuid();
        var operation = await StartOperationAsync<MovementResult>(
            operationKey,
            "ReleaseFunds",
            requestHash,
            transactionId,
            correlationId,
            transaction,
            cancellationToken);
        if (operation is not null)
        {
            return operation;
        }

        var transfer = CreateTransfer(
            request.PaymentReference,
            WalletAccount(wallet.WalletId, FinancialAccountType.WalletHeld),
            wallet.WalletId,
            WalletAccount(wallet.WalletId, FinancialAccountType.WalletAvailable),
            wallet.WalletId,
            hold.Amount,
            $"Release funds after failure evidence {request.FailureEvidenceId:N}",
            clock.UtcNow,
            request.Actor,
            HoldStatus.Released.ToString());
        await repository.InsertTransfersAsync(
            transactionId, operationKey, [transfer], transaction, cancellationToken);
        if (!await repository.SetHoldStatusAsync(
                request.HoldId, HoldStatus.Held, HoldStatus.Released, transaction, cancellationToken))
        {
            throw new InvalidOperationException("The locked payment hold changed during release.");
        }
        await AppendFinancialAuditAsync(transactionId, transfer, transaction, cancellationToken);
        var snapshot = await repository.GetWalletSnapshotAsync(wallet.WalletId, transaction, cancellationToken)
            ?? throw new InvalidOperationException("The released wallet disappeared.");
        var result = new MovementResult(request.OperationKey, transactionId, [snapshot]);
        await CompleteOperationAsync(operationKey, result, transaction, cancellationToken);
        return Result<MovementResult>.Success(result, correlationId);
    }

    public Task<Result<HoldSnapshot>> GetHoldAsync(
        PaymentWalletQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var correlationId = CorrelationId(query.Actor);
        if (string.IsNullOrWhiteSpace(query.PaymentReference))
        {
            return Task.FromResult(Failure<HoldSnapshot>(ErrorCode.InvalidInput, correlationId));
        }

        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var hold = await repository.GetHoldSnapshotAsync(query.PaymentReference, transaction, ct);
            if (hold is null)
            {
                return TransactionDecision<Result<HoldSnapshot>>.Rollback(
                    Failure<HoldSnapshot>(ErrorCode.NotFound, correlationId));
            }
            var wallet = await repository.GetWalletAsync(hold.WalletId, transaction, ct);
            if (wallet is null || !CanViewWallet(query.Actor, wallet))
            {
                return TransactionDecision<Result<HoldSnapshot>>.Rollback(
                    Failure<HoldSnapshot>(ErrorCode.Forbidden, correlationId));
            }
            return TransactionDecision<Result<HoldSnapshot>>.Rollback(
                Result<HoldSnapshot>.Success(hold, correlationId));
        }, cancellationToken);
    }

    public Task<Result<ImmutableArray<MovementView>>> GetPaymentMovementsAsync(
        PaymentWalletQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var correlationId = CorrelationId(query.Actor);
        if (string.IsNullOrWhiteSpace(query.PaymentReference))
        {
            return Task.FromResult(Failure<ImmutableArray<MovementView>>(ErrorCode.InvalidInput, correlationId));
        }
        if (!IsAdministrator(query.Actor))
        {
            return Task.FromResult(Failure<ImmutableArray<MovementView>>(ErrorCode.Forbidden, correlationId));
        }

        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var movements = await repository.GetPaymentMovementsAsync(query.PaymentReference, transaction, ct);
            return TransactionDecision<Result<ImmutableArray<MovementView>>>.Rollback(
                Result<ImmutableArray<MovementView>>.Success(movements, correlationId));
        }, cancellationToken);
    }

    internal Task<Result<AccountRegistration>> ProvisionAgentAsync(
        string name,
        string mobileNumber,
        string password,
        string reason,
        ActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var correlationId = CorrelationId(actor);
        if (!IsAdministrator(actor))
        {
            return Task.FromResult(Failure<AccountRegistration>(ErrorCode.Forbidden, correlationId));
        }
        if (!IsValidRegistration(name, mobileNumber, password) || string.IsNullOrWhiteSpace(reason))
        {
            return Task.FromResult(Failure<AccountRegistration>(ErrorCode.InvalidInput, correlationId));
        }

        var now = clock.UtcNow;
        var account = new AccountRecord(
            Guid.NewGuid(),
            ActorRole.Agent,
            name.Trim(),
            mobileNumber.Trim(),
            PasswordDigest.Create(password),
            true,
            false,
            VerificationLevel.Basic,
            true,
            AccountLimits.BasicDaily,
            null,
            null,
            null,
            null,
            0,
            1,
            now);
        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            if (!await repository.CreateAccountAsync(account, Guid.NewGuid(), transaction, ct))
            {
                return TransactionDecision<Result<AccountRegistration>>.Rollback(
                    Failure<AccountRegistration>(ErrorCode.InvalidInput, correlationId));
            }
            await AppendAdministrativeAuditAsync(
                actor,
                account.AccountId,
                "AgentProvisioned",
                null,
                AccountAuditSnapshot(account, null),
                reason.Trim(),
                transaction,
                ct);
            return TransactionDecision<Result<AccountRegistration>>.Commit(
                Result<AccountRegistration>.Success(
                    new AccountRegistration(account.AccountId, account.VerificationLevel, account.MobileVerified),
                    correlationId));
        }, cancellationToken);
    }

    internal Task<Result<AccountSnapshot>> ChangeAccountBlockStateAsync(
        Guid accountId,
        bool blocked,
        string reason,
        ActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var correlationId = CorrelationId(actor);
        if (!IsAdministrator(actor))
        {
            return Task.FromResult(Failure<AccountSnapshot>(ErrorCode.Forbidden, correlationId));
        }
        if (accountId == Guid.Empty || string.IsNullOrWhiteSpace(reason))
        {
            return Task.FromResult(Failure<AccountSnapshot>(ErrorCode.InvalidInput, correlationId));
        }

        return coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var wallet = await repository.GetWalletByOwnerAsync(accountId, transaction, ct);
            if (wallet is not null)
            {
                await repository.LockWalletsAsync([wallet.WalletId], transaction, ct);
            }
            var before = await repository.GetAccountAsync(accountId, transaction, ct);
            if (before is null)
            {
                return TransactionDecision<Result<AccountSnapshot>>.Rollback(
                    Failure<AccountSnapshot>(ErrorCode.NotFound, correlationId));
            }
            if (before.IsBlocked == blocked)
            {
                return TransactionDecision<Result<AccountSnapshot>>.Rollback(
                    Result<AccountSnapshot>.Success(before.ToSnapshot(), correlationId));
            }

            var changed = await repository.SetAccountBlockedAsync(accountId, blocked, transaction, ct);
            if (changed is null)
            {
                return TransactionDecision<Result<AccountSnapshot>>.Rollback(
                    Failure<AccountSnapshot>(ErrorCode.NotFound, correlationId));
            }
            await AppendAdministrativeAuditAsync(
                actor,
                accountId,
                blocked ? "AccountBlocked" : "AccountUnblocked",
                AccountAuditSnapshot(before, null),
                AccountAuditSnapshot(changed, null),
                reason.Trim(),
                transaction,
                ct);
            return TransactionDecision<Result<AccountSnapshot>>.Commit(
                Result<AccountSnapshot>.Success(changed.ToSnapshot(), correlationId));
        }, cancellationToken);
    }

    private async Task<Result<AccountSnapshot>> GetAccountCoreAsync(
        GetAccountQuery query,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var correlationId = CorrelationId(query.Actor);
        var account = await repository.GetAccountAsync(query.AccountId, transaction, cancellationToken);
        if (account is null)
        {
            return Failure<AccountSnapshot>(ErrorCode.NotFound, correlationId);
        }
        if (!CanViewAccount(query.Actor, account.AccountId))
        {
            return Failure<AccountSnapshot>(ErrorCode.Forbidden, correlationId);
        }

        return Result<AccountSnapshot>.Success(account.ToSnapshot(), correlationId);
    }

    private async Task<Result<WalletSnapshot>> GetWalletBalanceCoreAsync(
        WalletBalanceQuery query,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var correlationId = CorrelationId(query.Actor);
        var wallet = query.AccountId is Guid accountId
            ? await repository.GetWalletByOwnerAsync(accountId, transaction, cancellationToken)
            : await repository.GetWalletAsync(query.WalletId!.Value, transaction, cancellationToken);
        if (wallet is null)
        {
            return Failure<WalletSnapshot>(ErrorCode.NotFound, correlationId);
        }
        if (!CanViewWallet(query.Actor, wallet))
        {
            return Failure<WalletSnapshot>(ErrorCode.Forbidden, correlationId);
        }
        var snapshot = await repository.GetWalletSnapshotAsync(wallet.WalletId, transaction, cancellationToken);
        return snapshot is null
            ? Failure<WalletSnapshot>(ErrorCode.NotFound, correlationId)
            : Result<WalletSnapshot>.Success(snapshot, correlationId);
    }

    private static bool CanViewWallet(ActorContext actor, WalletRecord wallet)
    {
        if (IsAdministrator(actor) || actor.AccountId == wallet.OwnerAccountId)
        {
            return true;
        }
        var initiatorId = actor.OriginalInitiator?.AccountId;
        return initiatorId == wallet.OwnerAccountId
            && actor.OriginalInitiator?.Role is ActorRole.Customer or ActorRole.Agent;
    }

    private async Task AppendFinancialAuditAsync(
        Guid transactionId,
        LedgerTransfer transfer,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var auditResult = await audit.AppendFinancialAsync(
            new FinancialAuditRecord(
                transactionId,
                transfer.MovementId,
                transfer.Actor.OriginalInitiator ?? ToActorIdentity(transfer.Actor),
                ToActorIdentity(transfer.Actor),
                transfer.Sender,
                transfer.Receiver,
                new Money(transfer.Amount),
                transfer.Purpose,
                transfer.OccurredAtUtc,
                CorrelationId(transfer.Actor),
                transfer.PaymentReference),
            transaction,
            cancellationToken);
        if (!auditResult.IsSuccess)
        {
            throw new InvalidOperationException(
                $"The financial audit append failed with {auditResult.Error}.");
        }
    }

    private async Task AppendAdministrativeAuditAsync(
        ActorContext actor,
        Guid accountId,
        string action,
        AuditPropertySnapshot? before,
        AuditPropertySnapshot? after,
        string reason,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var result = await audit.AppendAdministrativeAsync(
            new AdministrativeAuditRecord(
                ToActorIdentity(actor),
                new AuditTarget("Account", accountId.ToString("N")),
                action,
                before,
                after,
                reason,
                clock.UtcNow,
                CorrelationId(actor)),
            transaction,
            cancellationToken);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(
                $"The administrative audit append failed with {result.Error}.");
        }
    }

    private Task EnqueueMobileVerificationAsync(
        Guid challengeId,
        AccountRecord account,
        string code,
        string correlationId,
        ITransactionContext transaction,
        CancellationToken cancellationToken) =>
        events.EnqueueAsync(
            new EventEnvelope<VerificationRequestedV1>(
                new EventMetadata(
                    challengeId,
                    nameof(VerificationRequestedV1),
                    1,
                    clock.UtcNow,
                    "accounts_wallet",
                    correlationId,
                    AggregateReference: account.AccountId.ToString("N"),
                    AggregateVersion: account.Version),
                new VerificationRequestedV1(
                    challengeId,
                    account.MobileNumber,
                    mobileCodeProtector.Protect(code))),
            transaction,
            cancellationToken);

    private async Task<ImmutableArray<WalletSnapshot>> GetSnapshotsAsync(
        IEnumerable<Guid> walletIds,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var snapshots = new List<WalletSnapshot>();
        foreach (var walletId in walletIds.Distinct().Order())
        {
            var snapshot = await repository.GetWalletSnapshotAsync(walletId, transaction, cancellationToken);
            if (snapshot is not null)
            {
                snapshots.Add(snapshot);
            }
        }

        return snapshots.ToImmutableArray();
    }

    private async Task<Result<T>?> FindOperationResultAsync<T>(
        string operationKey,
        string operationType,
        string requestHash,
        string correlationId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var existing = await repository.GetOperationAsync(operationKey, transaction, cancellationToken);
        return existing is null
            ? null
            : ReplayOperation<T>(existing, operationType, requestHash, correlationId);
    }

    private async Task<Result<T>?> StartOperationAsync<T>(
        string operationKey,
        string operationType,
        string requestHash,
        Guid transactionId,
        string correlationId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var operation = new WalletOperationRecord(
            operationKey,
            operationType,
            requestHash,
            transactionId,
            correlationId,
            null);
        if (await repository.TryStartOperationAsync(operation, transaction, cancellationToken))
        {
            return null;
        }

        var existing = await repository.GetOperationAsync(operationKey, transaction, cancellationToken)
            ?? throw new InvalidOperationException("A duplicate operation key disappeared.");
        return ReplayOperation<T>(existing, operationType, requestHash, correlationId);
    }

    private static Result<T> ReplayOperation<T>(
        WalletOperationRecord operation,
        string operationType,
        string requestHash,
        string correlationId)
    {
        if (operation.OperationType != operationType || operation.RequestHash != requestHash)
        {
            return Failure<T>(ErrorCode.IdempotencyConflict, correlationId);
        }
        if (operation.ResultJson is null)
        {
            throw new InvalidOperationException("A committed wallet operation has no result.");
        }
        var result = JsonSerializer.Deserialize<T>(operation.ResultJson)
            ?? throw new JsonException("The stored wallet operation result is empty.");
        return Result<T>.Success(result, operation.CorrelationId);
    }

    private async Task CompleteOperationAsync<T>(
        string operationKey,
        T result,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await repository.CompleteOperationAsync(
            operationKey,
            JsonSerializer.Serialize(result),
            transaction,
            cancellationToken);
    }

    private static LedgerTransfer CreateTransfer(
        string? paymentReference,
        FinancialAccountReference sender,
        Guid? senderWalletId,
        FinancialAccountReference receiver,
        Guid? receiverWalletId,
        decimal amount,
        string purpose,
        DateTimeOffset occurredAtUtc,
        ActorContext actor,
        string status) =>
        new(
            Guid.NewGuid(),
            paymentReference,
            sender,
            senderWalletId,
            receiver,
            receiverWalletId,
            amount,
            purpose,
            occurredAtUtc,
            actor,
            status);

    private static FinancialAccountReference WalletAccount(Guid walletId, FinancialAccountType type) =>
        new(walletId, type);

    private static bool IsValidRegistration(string? name, string? mobileNumber, string? password) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Trim().Length <= 200
        && !string.IsNullOrWhiteSpace(mobileNumber)
        && mobileNumber.Trim().Length <= 40
        && password is { Length: >= 8 and <= 256 };

    private static bool IsValidOperationKey(OperationKey operationKey) =>
        !string.IsNullOrWhiteSpace(operationKey.Value) && operationKey.Value.Length <= 200;

    private static bool IsSpendable(AccountRecord account) => account.IsActive && !account.IsBlocked;

    private static bool CanInitiatePayment(ActorContext actor) =>
        actor.Role is ActorRole.Customer or ActorRole.Agent or ActorRole.System;

    private static bool CanUseWallet(ActorContext actor, AccountRecord account)
    {
        if (actor.Role == ActorRole.System)
        {
            return true;
        }
        var actorId = actor.OriginalInitiator?.AccountId ?? actor.AccountId;
        var role = actor.OriginalInitiator?.Role ?? actor.Role;
        return actorId == account.AccountId && role == account.Role;
    }

    private static bool CanViewAccount(ActorContext actor, Guid accountId) =>
        actor.AccountId == accountId || IsAdministrator(actor);

    private static bool IsAdministrator(ActorContext actor) =>
        actor.Role is ActorRole.Administrator or ActorRole.Support or ActorRole.System;

    private static ActorIdentity ToActorIdentity(ActorContext actor) =>
        new(actor.AccountId, actor.Role);

    private static string CorrelationId(ActorContext actor) =>
        string.IsNullOrWhiteSpace(actor.CorrelationId) ? "accounts-wallet" : actor.CorrelationId;

    private static string NewCorrelationId() => Guid.NewGuid().ToString("N");

    private static string CreateMobileCode() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    private static string HashRequest<T>(T request) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));

    private static AuditPropertySnapshot AccountAuditSnapshot(
        AccountRecord account,
        VerificationRequestStatus? requestStatus)
    {
        var properties = ImmutableDictionary<string, string>.Empty
            .Add("role", account.Role.ToString())
            .Add("active", account.IsActive.ToString())
            .Add("blocked", account.IsBlocked.ToString())
            .Add("verificationLevel", account.VerificationLevel.ToString())
            .Add("mobileVerified", account.MobileVerified.ToString());
        if (requestStatus is not null)
        {
            properties = properties.Add("verificationRequestStatus", requestStatus.Value.ToString());
        }
        return new AuditPropertySnapshot(properties);
    }

    private static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) GetCairoDayBounds(DateTimeOffset utcNow)
    {
        var zone = CairoTimeZone.Value;
        var localDate = TimeZoneInfo.ConvertTime(utcNow, zone).Date;
        var localStart = new DateTimeOffset(localDate, zone.GetUtcOffset(localDate));
        var nextLocalDate = localDate.AddDays(1);
        var localEnd = new DateTimeOffset(nextLocalDate, zone.GetUtcOffset(nextLocalDate));
        return (localStart.ToUniversalTime(), localEnd.ToUniversalTime());
    }

    private static TimeZoneInfo ResolveCairoTimeZone()
    {
        foreach (var id in new[] { "Africa/Cairo", "Egypt Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        throw new InvalidOperationException("The Cairo time zone is unavailable.");
    }

    private static Result<T> Failure<T>(ErrorCode error, string correlationId) =>
        Result<T>.Failure(error, string.IsNullOrWhiteSpace(correlationId) ? "accounts-wallet" : correlationId);
}
