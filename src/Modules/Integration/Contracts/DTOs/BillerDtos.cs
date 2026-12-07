using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Integration.Contracts.DTOs;

public enum BillerCallbackMode
{
    None,
    Asynchronous
}

public sealed record IntegrationCapabilities(
    bool IsRegistered, bool CanInquire, bool CanQueryStatus, BillerCallbackMode CallbackMode);

public enum BillerAvailabilityStatus
{
    Available,
    Unavailable,
    Unknown
}

public sealed record Availability(BillerAvailabilityStatus Status, DateTimeOffset CheckedAtUtc);

public sealed record BillerInquiryResult(Money Principal, string BillReference, DateTimeOffset? ExpiresAtUtc);

public enum ExecutionClaimStatus
{
    NewlyAcquired,
    PreviouslyClaimed
}

public sealed record ExecutionClaim(
    Guid ClaimId, ExecutionClaimStatus Status, NewlyAcquiredExecutionClaim? Authorization);

/// <summary>In-process authorization attached only to a newly acquired execution claim.</summary>
public sealed class NewlyAcquiredExecutionClaim
{
    internal NewlyAcquiredExecutionClaim(Guid claimId, string paymentReference)
    {
        ClaimId = claimId;
        PaymentReference = paymentReference;
    }

    public Guid ClaimId { get; }
    public string PaymentReference { get; }
}

public enum DispatchStatus
{
    DefinitiveOutcome,
    AcceptedPendingConfirmation,
    Inconclusive
}

public sealed record DispatchResult(Guid ClaimId, DispatchStatus Status, OutcomeEvidence? Evidence);

public enum OutcomeSource
{
    LiveResponse,
    Callback,
    StatusQuery,
    Settlement
}

public sealed record OutcomeEvidence(
    Guid EvidenceId,
    string PaymentReference,
    ServiceKey Service,
    BillerOutcome Outcome,
    bool IsAuthoritative,
    OutcomeSource Source,
    DateTimeOffset ReceivedAtUtc,
    Money? Principal,
    string? ExternalReference,
    string? ReasonCode,
    string CorrelationId);

public sealed record ScheduleAck(
    string PaymentReference, DateTimeOffset UnknownSinceUtc, bool AlreadyScheduled);
