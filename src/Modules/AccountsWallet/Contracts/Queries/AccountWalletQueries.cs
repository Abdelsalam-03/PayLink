using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.AccountsWallet.Contracts.Queries;

public sealed record GetAccountQuery(ActorContext Actor, Guid AccountId);

// Select exactly one of AccountId and WalletId.
public sealed record WalletBalanceQuery(ActorContext Actor, Guid? AccountId, Guid? WalletId);

// Movement history is ordered by OccurredAtUtc descending, then MovementId descending.
public sealed record WalletHistoryQuery(ActorContext Actor, Guid WalletId, PageRequest Page);

public sealed record PaymentWalletQuery(ActorContext Actor, string PaymentReference);
