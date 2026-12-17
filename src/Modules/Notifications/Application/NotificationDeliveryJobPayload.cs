namespace PayLink.Notifications.Application;

internal sealed record NotificationDeliveryJobPayload(Guid DeliveryId);

internal sealed class NotificationDeliveryTransientException(string message) : Exception(message);
