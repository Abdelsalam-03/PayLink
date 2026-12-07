using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.BuildingBlocks.Contracts.Jobs;

public sealed record ScheduledJob<T>(
    string JobKey,
    string JobType,
    int SchemaVersion,
    DateTimeOffset DueAtUtc,
    T Payload,
    ActorContext Actor,
    int MaxAttempts,
    TimeSpan RetryDelay);

public interface IJobScheduler
{
    Task<bool> ScheduleAsync<T>(
        ScheduledJob<T> job,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default);

    Task<bool> CancelAsync(
        string jobKey,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default);
}

public interface IJobHandler<T>
{
    /// <summary>Handles retryable work. Handlers must make repeated work safe by job key.</summary>
    Task HandleAsync(ScheduledJob<T> job, CancellationToken cancellationToken = default);
}

public sealed record NightlyRunDueV1(string RunKey, DateOnly CairoDay, DateTimeOffset CutoffUtc, DateTimeOffset DueAtUtc);
