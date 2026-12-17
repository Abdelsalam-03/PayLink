using PayLink.Notifications.Contracts.DTOs;

namespace PayLink.Notifications.Application;

internal sealed record NotificationSendResult(bool Succeeded, string? SafeFailureReason, string? ProviderReference);

internal interface INotificationChannelSender
{
    Task<NotificationSendResult> SendAsync(
        NotificationChannel channel,
        string destinationReference,
        string subject,
        string body,
        CancellationToken cancellationToken);
}
