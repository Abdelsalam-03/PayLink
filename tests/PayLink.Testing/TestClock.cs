using PayLink.BuildingBlocks.Contracts.Time;

namespace PayLink.Testing;

public sealed class TestClock(DateTimeOffset initialTime) : IClock
{
    private long utcTicks = initialTime.UtcTicks;

    public DateTimeOffset UtcNow => new(Interlocked.Read(ref utcTicks), TimeSpan.Zero);

    public void Set(DateTimeOffset time) => Interlocked.Exchange(ref utcTicks, time.UtcTicks);

    public void Advance(TimeSpan interval)
    {
        long current;
        long next;
        do
        {
            current = Interlocked.Read(ref utcTicks);
            next = new DateTimeOffset(current, TimeSpan.Zero).Add(interval).UtcTicks;
        }
        while (Interlocked.CompareExchange(ref utcTicks, next, current) != current);
    }
}
