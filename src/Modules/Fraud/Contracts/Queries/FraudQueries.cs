using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Fraud.Contracts.Queries;

public sealed record PreviewEligibilityQuery(Guid PayerAccountId, Money Principal, Money Total, DateTimeOffset AtUtc);

public sealed record GetLimitsQuery(ActorContext Actor, VerificationLevel Level);
