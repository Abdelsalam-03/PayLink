using PayLink.Audit.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Audit.Contracts.Queries;

// Supply an exact target or payment reference. Order by OccurredAtUtc descending, then AuditId descending.
public sealed record AuditHistoryQuery(
    ActorContext Actor, AuditTarget? Target, string? PaymentReference, PageRequest Page);
