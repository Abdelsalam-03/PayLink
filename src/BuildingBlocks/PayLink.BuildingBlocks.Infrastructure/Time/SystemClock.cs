using PayLink.BuildingBlocks.Contracts.Time;

namespace PayLink.BuildingBlocks.Infrastructure.Time;

internal sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
