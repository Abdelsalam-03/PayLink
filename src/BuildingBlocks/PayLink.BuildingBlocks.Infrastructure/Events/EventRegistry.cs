using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.BuildingBlocks.Infrastructure.Events;

internal sealed record EventTypeRegistration(string Name, int Version, Type PayloadType);

internal sealed record EventSubscription(
    string Name,
    int Version,
    Type PayloadType,
    string ConsumerId,
    Func<IServiceProvider, string, ITransactionContext, CancellationToken, Task> HandleAsync);

internal sealed class EventRegistry
{
    private readonly Dictionary<(string Name, int Version), EventTypeRegistration> eventTypes;
    private readonly ILookup<(string Name, int Version), EventSubscription> subscribers;

    public EventRegistry(IEnumerable<EventTypeRegistration> eventTypes, IEnumerable<EventSubscription> subscribers)
    {
        this.eventTypes = eventTypes.ToDictionary(registration => (registration.Name, registration.Version));
        var registered = subscribers.ToArray();
        foreach (var subscriber in registered)
        {
            RequireType(subscriber.Name, subscriber.Version, subscriber.PayloadType);
        }

        if (registered.DistinctBy(subscriber => (subscriber.Name, subscriber.Version, subscriber.ConsumerId))
                .Count() != registered.Length)
        {
            throw new InvalidOperationException("A consumer is registered more than once for the same event contract.");
        }

        this.subscribers = registered.ToLookup(subscriber => (subscriber.Name, subscriber.Version));
    }

    internal void RequireType(string name, int version, Type payloadType)
    {
        if (Find(name, version).PayloadType != payloadType)
        {
            throw new InvalidOperationException("The event payload does not match the registered contract.");
        }
    }

    internal IEnumerable<EventSubscription> GetSubscribers(string name, int version)
    {
        Find(name, version);
        return subscribers[(name, version)];
    }

    private EventTypeRegistration Find(string name, int version) =>
        eventTypes.TryGetValue((name, version), out var registration)
            ? registration
            : throw new InvalidOperationException("The event contract name and version are unregistered.");
}
