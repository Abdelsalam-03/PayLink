using System.Collections.Immutable;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.AccountsWallet.Contracts.DTOs;

public enum HoldStatus
{
    Held,
    Captured,
    Released
}

public sealed record WalletSnapshot(Guid WalletId, Guid OwnerAccountId, Money Available, Money Held, long Version);

public sealed record HoldResult(Guid HoldId, Money Amount, WalletSnapshot Wallet);

public sealed record HoldSnapshot(
    Guid HoldId,
    string PaymentReference,
    Guid WalletId,
    Money Amount,
    HoldStatus Status,
    DateTimeOffset CreatedAtUtc,
    long Version);

public sealed record CommissionAllocation(Guid AgentWalletId, Money Amount);

public sealed record TopUpResult(Guid TransactionId, WalletSnapshot CustomerWallet);

public sealed record MovementResult(
    OperationKey OperationKey, Guid TransactionId, ImmutableArray<WalletSnapshot> AffectedWallets);

public sealed record MovementView(
    Guid TransactionId,
    Guid MovementId,
    string? PaymentReference,
    Guid SenderFinancialAccountId,
    Guid ReceiverFinancialAccountId,
    Money Amount,
    string Purpose,
    DateTimeOffset OccurredAtUtc,
    ActorContext Actor,
    string ResultingStatus);
