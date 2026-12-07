namespace PayLink.Notifications.Contracts.DTOs;

public enum DeliveryReferenceKind
{
    Payment,
    Verification
}

public sealed record DeliveryReference(DeliveryReferenceKind Kind, string Value);

public enum NotificationChannel
{
    Sms,
    Push,
    Email
}

public enum DeliveryState
{
    Pending,
    Delivered,
    Undelivered
}

public sealed record DeliveryIntent(Guid DeliveryId, Guid VerificationRequestId, NotificationChannel Channel);

public sealed record DeliverySnapshot(
    Guid DeliveryId,
    DeliveryReference Reference,
    NotificationChannel Channel,
    DeliveryState State,
    int AttemptCount,
    string? SafeFailureReason,
    DateTimeOffset? LastAttemptAtUtc);
