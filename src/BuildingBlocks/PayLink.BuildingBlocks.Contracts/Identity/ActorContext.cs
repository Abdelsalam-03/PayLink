namespace PayLink.BuildingBlocks.Contracts.Identity;

public enum ActorRole
{
    Anonymous,
    Customer,
    Agent,
    Support,
    Administrator,
    System
}

public sealed record ActorIdentity(Guid? AccountId, ActorRole Role);

public sealed record ActorContext(
    Guid? AccountId,
    ActorRole Role,
    string CorrelationId,
    ActorIdentity? OriginalInitiator = null);

public interface IActorContext
{
    ActorContext Current { get; }
}
