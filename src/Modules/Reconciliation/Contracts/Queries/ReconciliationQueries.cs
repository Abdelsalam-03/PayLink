using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Reconciliation.Contracts.DTOs;

namespace PayLink.Reconciliation.Contracts.Queries;

// Order by CompletedAtUtc descending, then RunId descending.
public sealed record ListReportsQuery(
    ActorContext Actor,
    PageRequest Page,
    DateOnly? CairoDay = null,
    Guid? BillerId = null,
    bool? IsEvidenceComplete = null);

// Order by DiscrepancyId ascending across pages.
public sealed record ListDiscrepanciesQuery(
    ActorContext Actor,
    PageRequest Page,
    DateOnly? CairoDay = null,
    Guid? BillerId = null,
    Guid? RunId = null,
    DiscrepancyReviewState? ReviewState = null,
    string? PaymentReference = null);

// Page the immutable discrepancy set by DiscrepancyId ascending.
public sealed record GetReportQuery(ActorContext Actor, Guid RunId, PageRequest Page);
