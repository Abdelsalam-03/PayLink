using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Payments.Contracts.Events;

public enum PaymentTerminalOutcome
{
    Completed,
    Refunded
}

// Refunded represents the committed release of a failed payment's hold.
public sealed record PaymentOutcomeV1(
    string PaymentReference,
    long AggregateVersion,
    ServiceKey Service,
    string BillerName,
    string ServiceName,
    PaymentTerminalOutcome Outcome,
    Money Principal,
    Money Fee,
    Money Total,
    Money? Commission,
    Guid PayerAccountId,
    string? ProtectedBeneficiaryContactReference,
    DateTimeOffset OccurredAtUtc,
    ErrorCode? FailureReason);

public sealed record PaymentUnknownV1(
    string PaymentReference,
    ServiceKey Service,
    Money Principal,
    PaymentStatus Status,
    DateTimeOffset UnknownSinceUtc,
    long AggregateVersion);

public sealed record PaymentHeldV1(
    string PaymentReference,
    ServiceKey Service,
    Money Principal,
    PaymentStatus Status,
    long AggregateVersion,
    DateTimeOffset OccurredAtUtc);
