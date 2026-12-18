using PayLink.Notifications.Contracts.DTOs;

namespace PayLink.Notifications.Domain;

internal sealed class NotificationOptions
{
    public const string SectionName = "PayLink:Notifications";

    public int SmsMaxRetries { get; set; } = 3;
    public int EmailMaxRetries { get; set; } = 3;
    public int PushMaxRetries { get; set; } = 3;
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    internal int GetMaxAttempts(NotificationChannel channel) => 1 + Math.Clamp(channel switch
    {
        NotificationChannel.Sms => SmsMaxRetries,
        NotificationChannel.Email => EmailMaxRetries,
        NotificationChannel.Push => PushMaxRetries,
        _ => SmsMaxRetries
    }, 0, 10);
}
