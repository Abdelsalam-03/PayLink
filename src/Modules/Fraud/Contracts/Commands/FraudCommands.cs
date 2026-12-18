using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Fraud.Contracts.Commands;

public sealed record EligibilityRequest(
    string PaymentReference,
    Guid PayerAccountId,
    AccountSnapshot Account,
    Money Principal,
    Money Total,
    OperationKey AttemptKey,
    DateTimeOffset AtUtc);

public sealed record FinalizeLimitCommand(Guid ReservationId, string PaymentReference, OperationKey OperationKey);

public sealed record ReleaseLimitCommand(Guid ReservationId, string PaymentReference, OperationKey OperationKey);

public sealed record RecordRejectedAttemptCommand(
    OperationKey AttemptKey, Guid PayerAccountId, DateTimeOffset AtUtc, ErrorCode ReasonCode);

public sealed record SetSupportBlockCommand(ActorContext Actor, Guid AccountId, string Reason);

public sealed record RemoveSupportBlockCommand(ActorContext Actor, Guid AccountId, string Reason);

public sealed record UpdateLimitPolicyCommand(
    ActorContext Actor,
    VerificationLevel Level,
    Money MinimumPrincipal,
    Money MaximumPrincipal,
    Money DailyTotalLimit,
    long ExpectedVersion);
