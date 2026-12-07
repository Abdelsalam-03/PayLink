using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.Integration.Tests;

public sealed class TechnicalInfrastructureTests
{
    [PostgresFact]
    public async Task Commit_and_abort_apply_to_both_participants_and_outbox()
    {
        await using var database = await PostgresFixture.CreateAsync();
        await using var services = database.NewProvider();
        var migrations = services.GetRequiredService<MigrationRunner>();
        await migrations.ApplyAsync(default);
        await migrations.ApplyAsync(default);
        Assert.True(await migrations.IsReadyAsync(default));
        var coordinator = services.GetRequiredService<ITransactionCoordinator>();
        var publisher = services.GetRequiredService<IEventPublisher>();
        var factory = services.GetRequiredService<PostgresCommandFactory>();

        async Task ParticipateAsync(ITransactionContext transaction, CancellationToken ct)
        {
            var reference = Guid.NewGuid();
            await using var alpha = factory.CreateCommand(
                "INSERT INTO test_alpha.participant_writes (id) VALUES (@id)", transaction);
            alpha.Parameters.AddWithValue("id", reference);
            await alpha.ExecuteNonQueryAsync(ct);
            await using var beta = factory.CreateCommand(
                "INSERT INTO test_beta.participant_writes (id) VALUES (@id)", transaction);
            beta.Parameters.AddWithValue("id", reference);
            await beta.ExecuteNonQueryAsync(ct);

            await publisher.EnqueueAsync(Envelope(reference, database.Clock.UtcNow), transaction, ct);
        }

        var rejected = await coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            await ParticipateAsync(transaction, ct);
            return TransactionDecision<string>.Rollback("rejected");
        });
        Assert.Equal("rejected", rejected);
        await AssertTransactionRowsAsync(services, 0);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.ExecuteAsync<bool>(async (transaction, ct) =>
            {
                await ParticipateAsync(transaction, ct);
                throw new InvalidOperationException("Simulated participant failure.");
            }));
        await AssertTransactionRowsAsync(services, 0);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.ExecuteAsync(async (transaction, ct) =>
            {
                await ParticipateAsync(transaction, ct);
                var nested = await coordinator.ExecuteAsync(
                    (_, _) => Task.FromResult(TransactionDecision<bool>.Commit(true)), ct);
                return TransactionDecision<bool>.Commit(nested);
            }));
        await AssertTransactionRowsAsync(services, 0);

        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            coordinator.ExecuteAsync(async (transaction, ct) =>
            {
                await ParticipateAsync(transaction, ct);
                cancellation.Cancel();
                return TransactionDecision<bool>.Commit(true);
            }, cancellation.Token));
        await AssertTransactionRowsAsync(services, 0);

        var committed = await coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            await ParticipateAsync(transaction, ct);
            return TransactionDecision<bool>.Commit(true);
        });
        Assert.True(committed);
        await AssertTransactionRowsAsync(services, 1);
    }

    [PostgresFact]
    public async Task Inbox_rolls_back_failed_effect_and_recovers_without_duplicate_effects()
    {
        await using var database = await PostgresFixture.CreateAsync();
        await using var original = database.NewProvider();
        await original.GetRequiredService<MigrationRunner>().ApplyAsync(default);
        database.Probe.FailAlpha = true;
        var publisher = original.GetRequiredService<IEventPublisher>();
        var envelope = Envelope(Guid.NewGuid(), database.Clock.UtcNow);
        await original.GetRequiredService<ITransactionCoordinator>().ExecuteAsync(async (transaction, ct) =>
        {
            await publisher.EnqueueAsync(envelope, transaction, ct);
            await publisher.EnqueueAsync(envelope, transaction, ct);
            return TransactionDecision<bool>.Commit(true);
        });

        var firstAttempt = original.GetRequiredService<DurableWorkProcessor>();
        Assert.True(await firstAttempt.ProcessOneAsync(QueueKind.Outbox, default));
        Assert.False(await firstAttempt.ProcessOneAsync(QueueKind.Outbox, default));
        Assert.Equal(0L, await CountAsync(original, "SELECT count(*) FROM test_alpha.consumer_effects"));
        Assert.Equal(1L, await CountAsync(original, "SELECT count(*) FROM test_beta.consumer_effects"));
        Assert.Equal(1L, await CountAsync(original, "SELECT count(*) FROM paylink_technical.inbox"));

        database.Probe.FailAlpha = false;
        database.Clock.Advance(original.GetRequiredService<PayLinkInfrastructureOptions>().OutboxRetryDelay);
        await using var replacement = database.NewProvider();
        var nextAttempt = replacement.GetRequiredService<DurableWorkProcessor>();
        Assert.True(await nextAttempt.ProcessOneAsync(QueueKind.Outbox, default));
        Assert.Equal(1L, await CountAsync(replacement, "SELECT count(*) FROM paylink_technical.outbox WHERE status = 1"));

        // Simulate an interrupted acknowledgment after the consumer effects have committed.
        await ExecuteAsync(replacement, "UPDATE paylink_technical.outbox SET status = 0");
        Assert.True(await nextAttempt.ProcessOneAsync(QueueKind.Outbox, default));
        Assert.Equal(1L, await CountAsync(replacement, "SELECT count(*) FROM test_alpha.consumer_effects"));
        Assert.Equal(1L, await CountAsync(replacement, "SELECT count(*) FROM test_beta.consumer_effects"));
        Assert.Equal(2L, await CountAsync(replacement, "SELECT count(*) FROM paylink_technical.inbox"));
    }

    [PostgresFact]
    public async Task Jobs_preserve_metadata_and_obey_due_times_deduplication_and_lease_fencing()
    {
        await using var database = await PostgresFixture.CreateAsync();
        await using var services = database.NewProvider();
        await services.GetRequiredService<MigrationRunner>().ApplyAsync(default);
        var actor = new ActorContext(null, ActorRole.System, "request-correlation",
            new ActorIdentity(Guid.NewGuid(), ActorRole.Customer));
        var due = database.Clock.UtcNow.AddMinutes(5);
        var retryable = new ScheduledJob<TestJob>("retryable", "test.job", 1, due, new TestJob(true),
            actor, 2, TimeSpan.FromSeconds(10));
        var coordinator = services.GetRequiredService<ITransactionCoordinator>();
        var scheduler = services.GetRequiredService<IJobScheduler>();
        await coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            Assert.True(await scheduler.ScheduleAsync(retryable, transaction, ct));
            Assert.False(await scheduler.ScheduleAsync(retryable, transaction, ct));
            Assert.True(await scheduler.ScheduleAsync(retryable with { JobKey = "cancelled" }, transaction, ct));
            Assert.True(await scheduler.CancelAsync("cancelled", transaction, ct));
            Assert.False(await scheduler.CancelAsync("cancelled", transaction, ct));
            return TransactionDecision<bool>.Commit(true);
        });

        var queue = services.GetRequiredService<DurableQueue>();
        Assert.Null(await queue.TryClaimAsync(QueueKind.Jobs, default));
        database.Clock.Advance(TimeSpan.FromMinutes(5));
        var lostLease = Assert.IsType<ClaimedWork>(await queue.TryClaimAsync(QueueKind.Jobs, default));
        Assert.Null(await queue.TryClaimAsync(QueueKind.Jobs, default));
        var cancelled = await coordinator.ExecuteAsync(async (transaction, ct) =>
            TransactionDecision<bool>.Commit(await scheduler.CancelAsync(retryable.JobKey, transaction, ct)));
        Assert.False(cancelled);

        database.Clock.Advance(services.GetRequiredService<PayLinkInfrastructureOptions>().LeaseDuration);
        await using var replacement = database.NewProvider();
        var replacementQueue = replacement.GetRequiredService<DurableQueue>();
        var claims = await Task.WhenAll(
            queue.TryClaimAsync(QueueKind.Jobs, default),
            replacementQueue.TryClaimAsync(QueueKind.Jobs, default));
        var newLease = Assert.Single(claims.OfType<ClaimedWork>());
        Assert.NotEqual(lostLease.LeaseToken, newLease.LeaseToken);
        await queue.CompleteAsync(QueueKind.Jobs, lostLease, default);
        Assert.Equal(0L, await CountAsync(replacement, "SELECT count(*) FROM paylink_technical.jobs WHERE status = 1"));
        await replacementQueue.FailAsync(QueueKind.Jobs, newLease, "test_failure", default);
        Assert.Null(await replacementQueue.TryClaimAsync(QueueKind.Jobs, default));
        Assert.Equal(1L, await CountAsync(replacement, "SELECT count(*) FROM paylink_technical.jobs WHERE status = 3"));

        await coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            Assert.True(await scheduler.ScheduleAsync(retryable with
            {
                JobKey = "handled",
                DueAtUtc = database.Clock.UtcNow,
                Payload = new TestJob(false)
            }, transaction, ct));
            return TransactionDecision<bool>.Commit(true);
        });
        var processor = replacement.GetRequiredService<DurableWorkProcessor>();
        Assert.True(await processor.ProcessOneAsync(QueueKind.Jobs, default));
        Assert.Equal(actor, database.Probe.LastJob?.Actor);
        Assert.Equal("handled", database.Probe.LastJob?.JobKey);
        Assert.Equal(1L, await CountAsync(replacement, "SELECT count(*) FROM paylink_technical.jobs WHERE status = 1"));

        await coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            Assert.True(await scheduler.ScheduleAsync(retryable with
            {
                JobKey = "handler-failure",
                DueAtUtc = database.Clock.UtcNow
            }, transaction, ct));
            return TransactionDecision<bool>.Commit(true);
        });
        Assert.True(await processor.ProcessOneAsync(QueueKind.Jobs, default));
        Assert.False(await processor.ProcessOneAsync(QueueKind.Jobs, default));
        database.Clock.Advance(retryable.RetryDelay);
        Assert.True(await processor.ProcessOneAsync(QueueKind.Jobs, default));
        Assert.Equal(2L, await CountAsync(replacement, "SELECT count(*) FROM paylink_technical.jobs WHERE status = 3"));
    }

    private static EventEnvelope<TestEvent> Envelope(Guid reference, DateTimeOffset utc) =>
        new(new EventMetadata(Guid.NewGuid(), "test.event", 1, utc, "test-fixture", "test-correlation"),
            new TestEvent(reference));

    private static async Task AssertTransactionRowsAsync(IServiceProvider services, long expected)
    {
        Assert.Equal(expected, await CountAsync(services, "SELECT count(*) FROM test_alpha.participant_writes"));
        Assert.Equal(expected, await CountAsync(services, "SELECT count(*) FROM test_beta.participant_writes"));
        Assert.Equal(expected, await CountAsync(services, "SELECT count(*) FROM paylink_technical.outbox"));
    }

    private static Task<long> CountAsync(IServiceProvider services, string sql) =>
        services.GetRequiredService<ITransactionCoordinator>().ExecuteAsync(async (transaction, ct) =>
        {
            await using var command = services.GetRequiredService<PostgresCommandFactory>().CreateCommand(sql, transaction);
            var value = await command.ExecuteScalarAsync(ct);
            return TransactionDecision<long>.Rollback(Assert.IsType<long>(value));
        });

    private static Task ExecuteAsync(IServiceProvider services, string sql) =>
        services.GetRequiredService<ITransactionCoordinator>().ExecuteAsync(async (transaction, ct) =>
        {
            await using var command = services.GetRequiredService<PostgresCommandFactory>().CreateCommand(sql, transaction);
            await command.ExecuteNonQueryAsync(ct);
            return TransactionDecision<bool>.Commit(true);
        });
}
