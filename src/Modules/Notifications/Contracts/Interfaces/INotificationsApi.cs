using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Notifications.Contracts.Queries;

namespace PayLink.Notifications.Contracts.Interfaces;

public interface INotificationsApi
{
    Task<Result<Page<DeliverySnapshot>>> GetDeliveryStatusAsync(
        GetDeliveryStatusQuery query, CancellationToken cancellationToken = default);
}
