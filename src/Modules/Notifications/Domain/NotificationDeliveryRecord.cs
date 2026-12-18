using PayLink.Notifications.Contracts.DTOs;

namespace PayLink.Notifications.Domain;

internal sealed record NotificationDeliveryRecord(
    Guid DeliveryId,
    DeliveryReference Reference,
    Guid? SourceEventId,
    NotificationChannel Channel,
    Guid? RecipientAccountId,
    string DestinationReference,
    string TemplateKey,
    string TemplateDataJson,
    DeliveryState State,
    int AttemptCount,
    int MaxAttempts,
    string? SafeFailureReason,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastAttemptAtUtc)
{
    internal static NotificationDeliveryRecord Create(
        Guid deliveryId,
        DeliveryReference reference,
        Guid? sourceEventId,
        NotificationChannel channel,
        Guid? recipientAccountId,
        string destinationReference,
        string templateKey,
        string templateDataJson,
        int maxAttempts,
        DateTimeOffset createdAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference.Value);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationReference);
        ArgumentException.ThrowIfNullOrWhiteSpace(templateKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);

        return new NotificationDeliveryRecord(
            deliveryId,
            reference,
            sourceEventId,
            channel,
            recipientAccountId,
            destinationReference,
            templateKey,
            templateDataJson,
            DeliveryState.Pending,
            0,
            maxAttempts,
            null,
            createdAtUtc.ToUniversalTime(),
            null);
    }

    internal NotificationDeliveryRecord RecordSuccess(DateTimeOffset attemptedAtUtc)
    {
        if (State != DeliveryState.Pending)
        {
            return this;
        }

        return this with
        {
            State = DeliveryState.Delivered,
            AttemptCount = AttemptCount + 1,
            SafeFailureReason = null,
            LastAttemptAtUtc = attemptedAtUtc.ToUniversalTime()
        };
    }

    internal NotificationDeliveryRecord RecordFailure(string? rawReason, DateTimeOffset attemptedAtUtc)
    {
        if (State != DeliveryState.Pending)
        {
            return this;
        }

        var nextAttempt = AttemptCount + 1;
        var nextState = nextAttempt >= MaxAttempts ? DeliveryState.Undelivered : DeliveryState.Pending;
        return this with
        {
            State = nextState,
            AttemptCount = nextAttempt,
            SafeFailureReason = NotificationTemplates.SanitizeFailureReason(rawReason),
            LastAttemptAtUtc = attemptedAtUtc.ToUniversalTime()
        };
    }

    internal NotificationDeliveryRecord MarkTerminalUndelivered(string rawReason, DateTimeOffset attemptedAtUtc)
    {
        if (State != DeliveryState.Pending)
        {
            return this;
        }

        return this with
        {
            State = DeliveryState.Undelivered,
            AttemptCount = AttemptCount + 1,
            SafeFailureReason = NotificationTemplates.SanitizeFailureReason(rawReason),
            LastAttemptAtUtc = attemptedAtUtc.ToUniversalTime()
        };
    }

    internal DeliverySnapshot ToSnapshot() =>
        new(DeliveryId, Reference, Channel, State, AttemptCount, SafeFailureReason, LastAttemptAtUtc);
}
