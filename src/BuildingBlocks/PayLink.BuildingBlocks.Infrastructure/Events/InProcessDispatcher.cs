using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.BuildingBlocks.Infrastructure.Events;

internal sealed class InProcessDispatcher(
    EventRegistry registry,
    IServiceScopeFactory scopeFactory,
    ITransactionCoordinator coordinator,
    PostgresCommandFactory commands,
    DurableQueue queue,
    IClock clock)
{
    internal async Task DispatchAsync(ClaimedWork work, CancellationToken cancellationToken)
    {
        var eventId = Guid.Parse(work.Key);
        ExceptionDispatchInfo? firstFailure = null;
        foreach (var subscription in registry.GetSubscribers(work.ContractName, work.Version))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await coordinator.ExecuteAsync(async (transaction, ct) =>
                {
                    if (!await queue.HoldOutboxLeaseAsync(work, transaction, ct))
                    {
                        throw new InvalidOperationException("The outbox delivery lease expired.");
                    }

                    await using var inbox = commands.CreateCommand("""
                        INSERT INTO paylink_technical.inbox (consumer_id, event_id, processed_at)
                        VALUES (@consumer, @event, @now)
                        ON CONFLICT (consumer_id, event_id) DO NOTHING;
                        """, transaction);
                    inbox.Parameters.AddWithValue("consumer", subscription.ConsumerId);
                    inbox.Parameters.AddWithValue("event", eventId);
                    inbox.Parameters.AddWithValue("now", clock.UtcNow.ToUniversalTime());
                    if (await inbox.ExecuteNonQueryAsync(ct) == 1)
                    {
                        await subscription.HandleAsync(scope.ServiceProvider, work.Message, transaction, ct);
                    }

                    return TransactionDecision<bool>.Commit(true);
                }, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Give other consumers their own chance to commit before retrying failed deliveries.
                firstFailure ??= ExceptionDispatchInfo.Capture(exception);
            }
        }

        firstFailure?.Throw();
    }
}
