using System.Text.Json;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.BuildingBlocks.Infrastructure.Jobs;

internal sealed class PostgresJobScheduler(DurableQueue queue, JobRegistry registry) : IJobScheduler
{
    public Task<bool> ScheduleAsync<T>(
        ScheduledJob<T> job,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(job.Actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(job.JobKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(job.Actor.CorrelationId);
        if (job.MaxAttempts is < 1 or > 100
            || job.RetryDelay <= TimeSpan.Zero || job.RetryDelay > TimeSpan.FromDays(30))
        {
            throw new ArgumentException("A durable job needs bounded retries and a positive retry delay.", nameof(job));
        }

        var registration = registry.GetHandler(job.JobType, job.SchemaVersion);
        if (registration.PayloadType != typeof(T))
        {
            throw new InvalidOperationException("The job payload does not match the registered contract.");
        }

        var utc = job.DueAtUtc.ToUniversalTime();
        return queue.EnqueueAsync(QueueKind.Jobs, job.JobKey, job.JobType, job.SchemaVersion,
            JsonSerializer.Serialize(job with { DueAtUtc = utc }), utc, job.MaxAttempts,
            job.RetryDelay, transaction, cancellationToken);
    }

    public Task<bool> CancelAsync(string jobKey, ITransactionContext transaction, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobKey);
        return queue.CancelJobAsync(jobKey, transaction, cancellationToken);
    }
}
