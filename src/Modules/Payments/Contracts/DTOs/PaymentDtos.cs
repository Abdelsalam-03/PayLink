using System.Collections.Immutable;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Payments.Contracts.DTOs;

public sealed record PaymentQuote(
    ServiceKey Service,
    string? BillReference,
    ValidatedInputs? NormalizedInputs,
    string? InquiryReference,
    Money Principal,
    Money Fee,
    Money Total,
    long PricingVersion,
    long CatalogVersion,
    DateTimeOffset QuotedAtUtc,
    DateTimeOffset? ExpiresAtUtc);

// A pre-admission result such as a changed quote can have no payment reference or state.
public sealed record PaymentResult(
    string? PaymentReference,
    PaymentStatus? Status,
    Money Principal,
    Money Fee,
    Money Total,
    HoldStatus? HoldStatus,
    ErrorCode? ReasonCode,
    PaymentQuote? UpdatedQuote);

public sealed record PaymentServiceView(ServiceKey Service, string BillerName, string ServiceName);

public sealed record PaymentBeneficiaryView(Guid? CustomerAccountId, string? MaskedMobileNumber);

public sealed record PaymentSnapshot(
    string PaymentReference,
    PaymentStatus Status,
    Guid PayerWalletId,
    ActorIdentity? InitiatingActor,
    PaymentBeneficiaryView? Beneficiary,
    PaymentServiceView Service,
    string? BillReference,
    Money Principal,
    Money Fee,
    Money Total,
    Money? Commission,
    long PricingVersion,
    long CatalogVersion,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? UnknownSinceUtc,
    DateTimeOffset? FinalizedAtUtc,
    HoldStatus? HoldStatus,
    ErrorCode? ReasonCode,
    long AggregateVersion);

public sealed record PaymentSummary(
    string PaymentReference,
    PaymentStatus Status,
    PaymentServiceView Service,
    Money Principal,
    Money Fee,
    Money Total,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public enum PaymentHistorySource
{
    Payments,
    AccountsWallet,
    Integration,
    Audit
}

public sealed record PaymentHistoryItem(
    PaymentHistorySource Source,
    string Type,
    DateTimeOffset OccurredAtUtc,
    ActorIdentity? Actor,
    string SafeDetail,
    string? RelatedReference);

// Items are ordered by OccurredAtUtc ascending, with a deterministic tie-breaker.
public sealed record PaymentHistory(PaymentSnapshot Payment, ImmutableArray<PaymentHistoryItem> Items);

public sealed record SettlementPaymentView(
    string PaymentReference,
    ServiceKey Service,
    Money Principal,
    PaymentStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? SentAtUtc,
    DateTimeOffset? FinalizedAtUtc,
    long VersionAtCutoff);
