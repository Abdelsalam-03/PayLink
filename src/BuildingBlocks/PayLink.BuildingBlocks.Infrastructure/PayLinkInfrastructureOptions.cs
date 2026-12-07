namespace PayLink.BuildingBlocks.Infrastructure;

public sealed class PayLinkInfrastructureOptions
{
    public bool ApplyMigrations { get; set; } = true;
    public bool EnableWorkers { get; set; } = true;
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan WorkTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public int OutboxMaxAttempts { get; set; } = 10;
    public TimeSpan OutboxRetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    internal void Validate()
    {
        if (PollInterval <= TimeSpan.Zero || PollInterval > TimeSpan.FromMinutes(1)
            || WorkTimeout <= TimeSpan.Zero || WorkTimeout >= LeaseDuration
            || LeaseDuration > TimeSpan.FromHours(1)
            || OutboxMaxAttempts is < 1 or > 100
            || OutboxRetryDelay <= TimeSpan.Zero || OutboxRetryDelay > TimeSpan.FromDays(1))
        {
            throw new ArgumentException("The PayLink worker timing or retry options are invalid.");
        }
    }
}
