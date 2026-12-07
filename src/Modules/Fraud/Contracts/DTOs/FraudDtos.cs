using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Fraud.Contracts.DTOs;

public enum LimitReservationStatus
{
    Reserved,
    Finalized,
    Released
}

public sealed record EligibilityResult(
    bool Permitted,
    ErrorCode? ReasonCode,
    Money RemainingDailyCapacity,
    Guid? ReservationId,
    DateTimeOffset? BlockExpiresAtUtc,
    long RuleVersion);

public sealed record LimitResult(
    Guid ReservationId,
    string PaymentReference,
    DateOnly CairoDay,
    Money RemainingDailyCapacity,
    LimitReservationStatus Status,
    long RuleVersion);

public sealed record LimitPolicySnapshot(
    VerificationLevel Level,
    Money MinimumPrincipal,
    Money MaximumPrincipal,
    Money DailyTotalLimit,
    long Version);

public sealed record AccountBlockView(DateTimeOffset StartedAtUtc, DateTimeOffset? ExpiresAtUtc, string Reason);

public sealed record BlockSnapshot(Guid AccountId, AccountBlockView? SupportBlock, AccountBlockView? AutomaticBlock);
