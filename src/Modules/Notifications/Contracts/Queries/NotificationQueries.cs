using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Notifications.Contracts.DTOs;

namespace PayLink.Notifications.Contracts.Queries;

// Order by DeliveryId ascending across pages.
public sealed record GetDeliveryStatusQuery(ActorContext Actor, DeliveryReference Reference, PageRequest Page);
