using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Notifications.Domain;

namespace PayLink.Notifications.Application;

internal interface INotificationRepository
{
    Task<NotificationDeliveryRecord?> TryCreateDeliveryAsync(
        NotificationDeliveryRecord delivery, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<NotificationDeliveryRecord?> GetByIdAsync(
        Guid deliveryId, ITransactionContext transaction, CancellationToken cancellationToken);

    Task UpdateDeliveryAndLogAttemptAsync(
        NotificationDeliveryRecord updated,
        bool succeeded,
        string? providerReference,
        ITransactionContext transaction,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<NotificationDeliveryRecord>> ListByReferenceAsync(
        DeliveryReference reference,
        Guid? afterDeliveryId,
        int limit,
        ITransactionContext transaction,
        CancellationToken cancellationToken);
}
