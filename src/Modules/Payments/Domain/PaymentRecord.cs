using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Payments.Domain;

/// <summary>The accepted terms frozen at confirmation, plus the current lifecycle fields.</summary>
internal sealed record PaymentRecord
{
    public required string Reference { get; init; }
    public required PaymentStatus Status { get; init; }
    public long Version { get; init; } = 1;
    public required ActorIdentity Initiator { get; init; }
    public required Guid PayerAccountId { get; init; }
    public Guid PayerWalletId { get; init; }
    public Guid? CustomerAccountId { get; init; }
    public required string BeneficiaryMobile { get; init; }
    public string? BeneficiaryContactReference { get; init; }
    public required ServiceKey Service { get; init; }
    public required string BillerName { get; init; }
    public required string ServiceName { get; init; }
    public required string BillReference { get; init; }
    public required ValidatedInputs Inputs { get; init; }
    public required Money Principal { get; init; }
    public required Money Fee { get; init; }
    public required Money Total { get; init; }
    public Money? Commission { get; init; }
    public decimal? CommissionRate { get; init; }
    public long PricingVersion { get; init; }
    public long CatalogVersion { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
    public DateTimeOffset? SentAtUtc { get; init; }
    public DateTimeOffset? UnknownSinceUtc { get; init; }
    public DateTimeOffset? FinalizedAtUtc { get; init; }
    public Guid? HoldId { get; init; }
    public HoldStatus? HoldStatus { get; init; }
    public Guid? ReservationId { get; init; }
    public ErrorCode? ReasonCode { get; init; }
    public required string CorrelationId { get; init; }

    public PaymentRecord Move(PaymentStatus target, DateTimeOffset at) => this with
    {
        Status = PaymentState.For(Status).MoveTo(target).Status,
        Version = Version + 1,
        UpdatedAtUtc = at,
        SentAtUtc = target == PaymentStatus.SentToBiller ? at : SentAtUtc,
        UnknownSinceUtc = target == PaymentStatus.Unknown ? at : UnknownSinceUtc,
        FinalizedAtUtc = PaymentState.For(target).IsFinal ? at : FinalizedAtUtc
    };
}
