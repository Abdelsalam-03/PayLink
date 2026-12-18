using System.Collections.Immutable;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Domain;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.AccountsWallet.Application;

internal interface IAccountsWalletRepository
{
    Task<bool> CreateAccountAsync(AccountRecord account, Guid walletId, ITransactionContext transaction,
        CancellationToken cancellationToken);

    Task<AccountRecord?> GetAccountAsync(Guid accountId, ITransactionContext transaction,
        CancellationToken cancellationToken);

    Task<AccountRecord?> GetAccountByMobileAsync(string mobileNumber, ITransactionContext transaction,
        CancellationToken cancellationToken);

    Task UpdateMobileChallengeAsync(
        Guid accountId, string codeHash, DateTimeOffset expiresAtUtc, ITransactionContext transaction,
        CancellationToken cancellationToken);

    Task<int> IncrementMobileCodeAttemptsAsync(
        Guid accountId, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<AccountRecord?> CompleteMobileVerificationAsync(
        Guid accountId, DateTimeOffset verifiedAtUtc, ITransactionContext transaction,
        CancellationToken cancellationToken);

    Task<VerificationRequestRecord?> GetVerificationRequestAsync(
        Guid verificationRequestId, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<VerificationRequestRecord?> GetPendingVerificationRequestAsync(
        Guid accountId, ITransactionContext transaction, CancellationToken cancellationToken);

    Task CreateVerificationRequestAsync(
        VerificationRequestRecord request, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<AccountRecord?> CompleteVerificationReviewAsync(
        VerificationRequestRecord request, ActorIdentity reviewer, DateTimeOffset reviewedAtUtc,
        ITransactionContext transaction, CancellationToken cancellationToken);

    Task<AccountRecord?> SetAccountBlockedAsync(
        Guid accountId, bool blocked, ITransactionContext transaction, CancellationToken cancellationToken);

    Task InsertAccessSessionAsync(
        string tokenHash, Guid accountId, DateTimeOffset expiresAtUtc, DateTimeOffset createdAtUtc,
        ITransactionContext transaction, CancellationToken cancellationToken);

    Task<WalletRecord?> GetWalletByOwnerAsync(
        Guid ownerAccountId, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<WalletRecord?> GetWalletAsync(
        Guid walletId, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<IReadOnlyList<WalletRecord>> LockWalletsAsync(
        IReadOnlyCollection<Guid> walletIds, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<WalletSnapshot?> GetWalletSnapshotAsync(
        Guid walletId, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<decimal> GetDailyUsageAsync(
        Guid walletId, DateTimeOffset dayStartUtc, DateTimeOffset dayEndUtc,
        ITransactionContext transaction, CancellationToken cancellationToken);

    Task InsertTransfersAsync(
        Guid transactionId, string operationKey, IReadOnlyList<LedgerTransfer> transfers,
        ITransactionContext transaction, CancellationToken cancellationToken);

    Task CreateHoldAsync(HoldRecord hold, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<HoldRecord?> GetHoldByIdAsync(
        Guid holdId, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<HoldRecord?> GetHoldByPaymentReferenceAsync(
        string paymentReference, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<bool> SetHoldStatusAsync(
        Guid holdId, HoldStatus expected, HoldStatus status,
        ITransactionContext transaction, CancellationToken cancellationToken);

    Task<WalletOperationRecord?> GetOperationAsync(
        string operationKey, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<bool> TryStartOperationAsync(
        WalletOperationRecord operation, ITransactionContext transaction, CancellationToken cancellationToken);

    Task CompleteOperationAsync(
        string operationKey, string resultJson, ITransactionContext transaction,
        CancellationToken cancellationToken);

    Task<Page<MovementView>> GetWalletHistoryAsync(
        Guid walletId, PageRequest page, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<ImmutableArray<MovementView>> GetPaymentMovementsAsync(
        string paymentReference, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<HoldSnapshot?> GetHoldSnapshotAsync(
        string paymentReference, ITransactionContext transaction, CancellationToken cancellationToken);
}
