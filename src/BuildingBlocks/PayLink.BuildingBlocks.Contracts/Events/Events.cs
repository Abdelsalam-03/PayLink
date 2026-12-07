using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.BuildingBlocks.Contracts.Events;

public sealed record EventMetadata(
    Guid EventId,
    string EventType,
    int SchemaVersion,
    DateTimeOffset OccurredAtUtc,
    string Producer,
    string CorrelationId,
    Guid? CausationId = null,
    string? AggregateReference = null,
    long? AggregateVersion = null);

public sealed record EventEnvelope<T>(EventMetadata Metadata, T Payload);

public interface IEventPublisher
{
    Task EnqueueAsync<T>(
        EventEnvelope<T> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default);
}

public interface IEventHandler<T>
{
    /// <summary>Persists local effects in the supplied inbox transaction.</summary>
    Task HandleAsync(
        EventEnvelope<T> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default);
}
