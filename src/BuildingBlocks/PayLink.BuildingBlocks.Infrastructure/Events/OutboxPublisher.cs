using System.Text.Json;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.BuildingBlocks.Infrastructure.Events;

internal sealed class OutboxPublisher(
    DurableQueue queue,
    PostgresCommandFactory commands,
    EventRegistry registry,
    IClock clock,
    PayLinkInfrastructureOptions options) : IEventPublisher
{
    public async Task EnqueueAsync<T>(
        EventEnvelope<T> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(message.Metadata);
        var metadata = message.Metadata;
        if (metadata.EventId == Guid.Empty)
        {
            throw new ArgumentException("Outbox events need an ID.", nameof(message));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(metadata.Producer);
        ArgumentException.ThrowIfNullOrWhiteSpace(metadata.CorrelationId);
        registry.RequireType(metadata.EventType, metadata.SchemaVersion, typeof(T));
        var envelope = message with { Metadata = metadata with { OccurredAtUtc = metadata.OccurredAtUtc.ToUniversalTime() } };
        var serialized = JsonSerializer.Serialize(envelope);
        var key = metadata.EventId.ToString("D");
        var inserted = await queue.EnqueueAsync(QueueKind.Outbox, key, metadata.EventType,
            metadata.SchemaVersion, serialized, clock.UtcNow, options.OutboxMaxAttempts,
            options.OutboxRetryDelay, transaction, cancellationToken);

        if (!inserted)
        {
            await using var compare = commands.CreateCommand("""
                SELECT message = CAST(@message AS jsonb) FROM paylink_technical.outbox
                WHERE item_key = @key;
                """, transaction);
            compare.Parameters.AddWithValue("message", serialized);
            compare.Parameters.AddWithValue("key", key);
            if (await compare.ExecuteScalarAsync(cancellationToken) is not true)
            {
                throw new InvalidOperationException("The event ID already identifies a different envelope.");
            }
        }
    }
}
