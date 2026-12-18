using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Reconciliation.Contracts.DTOs;

public sealed record ReconciliationRun(
    Guid RunId,
    Guid ImportId,
    Guid BillerId,
    DateOnly CairoDay,
    DateTimeOffset CutoffUtc,
    DateTimeOffset CompletedAtUtc,
    bool IsEvidenceComplete,
    int DiscrepancyCount);

public enum DiscrepancyType
{
    MissingFromPayLink,
    MissingFromSettlement,
    AmountMismatch,
    OutcomeMismatch
}

public enum DiscrepancyReviewState
{
    PendingReview,
    Reviewed
}

public sealed record DiscrepancyView(
    Guid DiscrepancyId,
    Guid RunId,
    string PaymentReference,
    PaymentStatus? PayLinkStatus,
    Money? PayLinkPrincipal,
    BillerOutcome? BillerStatus,
    Money? BillerPrincipal,
    DiscrepancyType Type,
    Guid? EvidenceId,
    bool IsEvidenceComplete,
    DiscrepancyReviewState ReviewState);

public sealed record ReconciliationReport(ReconciliationRun Run, Page<DiscrepancyView> Discrepancies);

public sealed record ReviewResult(
    Guid DiscrepancyId, DiscrepancyReviewState ReviewState, Guid ReviewerAccountId, DateTimeOffset ReviewedAtUtc);
