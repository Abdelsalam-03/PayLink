namespace PayLink.BuildingBlocks.Contracts.Time;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
