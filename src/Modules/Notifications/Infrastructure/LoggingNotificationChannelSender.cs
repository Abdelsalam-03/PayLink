using Microsoft.Extensions.Logging;
using PayLink.Notifications.Application;
using PayLink.Notifications.Contracts.DTOs;

namespace PayLink.Notifications.Infrastructure;

internal sealed class LoggingNotificationChannelSender(ILogger<LoggingNotificationChannelSender> logger)
    : INotificationChannelSender
{
    public Task<NotificationSendResult> SendAsync(
        NotificationChannel channel,
        string destinationReference,
        string subject,
        string body,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var providerRef = $"local-{channel.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}";
        logger.LogInformation(
            "PayLink local notification dispatched via {Channel} with provider ref {ProviderRef}.",
            channel,
            providerRef);

        return Task.FromResult(new NotificationSendResult(true, null, providerRef));
    }
}
