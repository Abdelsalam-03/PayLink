using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Reconciliation.Contracts.DTOs;

namespace PayLink.Reconciliation.Domain;

internal sealed record PaymentProjectionRecord(
    string PaymentReference,
    ServiceKey Service,
    Money Principal,
    PaymentStatus Status,
    long AggregateVersion,
    DateTimeOffset UpdatedAtUtc);

internal sealed record SettlementImportRecord(
    Guid ImportId,
    Guid BillerId,
    DateOnly CairoDay,
    string Checksum,
    bool IsComplete,
    DateTimeOffset ReceivedAtUtc,
    Guid? ComparedRunId);

internal sealed record DiscrepancyRecord(
    Guid DiscrepancyId,
    Guid RunId,
    Guid BillerId,
    DateOnly CairoDay,
    string PaymentReference,
    PaymentStatus? PayLinkStatus,
    Money? PayLinkPrincipal,
    BillerOutcome? BillerStatus,
    Money? BillerPrincipal,
    DiscrepancyType Type,
    Guid? EvidenceId,
    bool IsEvidenceComplete,
    DiscrepancyReviewState ReviewState,
    Guid? ReviewerAccountId,
    string? ReviewReason,
    DateTimeOffset? ReviewedAtUtc)
{
    internal DiscrepancyView ToView() =>
        new(DiscrepancyId,
            RunId,
            PaymentReference,
            PayLinkStatus,
            PayLinkPrincipal,
            BillerStatus,
            BillerPrincipal,
            Type,
            EvidenceId,
            IsEvidenceComplete,
            ReviewState);
}
