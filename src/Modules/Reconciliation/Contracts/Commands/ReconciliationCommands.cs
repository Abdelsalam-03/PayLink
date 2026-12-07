using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Reconciliation.Contracts.Commands;

public sealed record MarkReviewedCommand(ActorContext Actor, Guid DiscrepancyId, string Reason);
