using Microsoft.Extensions.Configuration;
using PayLink.BuildingBlocks.Contracts.Time;

namespace PayLink.Integration.Infrastructure;

internal enum BillerRequestKind { Execution, Inquiry, Status, Probe }

internal static class BillerRequestOptions
{
    internal static readonly HttpRequestOptionsKey<BillerRequestKind> Kind = new("PayLink.BillerRequestKind");

    internal static void Mark(HttpRequestMessage request, BillerRequestKind kind) =>
        request.Options.Set(Kind, kind);
}

internal sealed record BillerIsolationSettings(int MaxConcurrent, int MaxQueue, TimeSpan QueueWait,
    TimeSpan Timeout, int FailureThreshold, TimeSpan BreakDuration, int ReadMaxAttempts,
    TimeSpan RetryDelay)
{
    // The handler enforces Timeout on each provider attempt. HttpClient's outer cap
    // must also allow the bounded queue wait and one repeatable retry.
    internal TimeSpan OverallTimeout => QueueWait +
        TimeSpan.FromTicks(Timeout.Ticks * ReadMaxAttempts) +
        TimeSpan.FromTicks(RetryDelay.Ticks * (ReadMaxAttempts - 1)) + TimeSpan.FromSeconds(2);

    internal static BillerIsolationSettings Read(IConfiguration? configuration, string biller, TimeSpan timeout)
    {
        var section = configuration?.GetSection($"PayLink:Integration:Billers:{biller}:Isolation");
        int Number(string key, int fallback, int minimum, int maximum)
        {
            var value = fallback;
            if (section?[key] is { } text &&
                (!int.TryParse(text, out value) || value < minimum || value > maximum))
            {
                throw new InvalidOperationException($"{biller}:Isolation:{key} must be between {minimum} and {maximum}.");
            }

            return value;
        }

        return new(Number("MaxConcurrent", 512, 1, 4096), Number("MaxQueue", 512, 0, 4096),
            TimeSpan.FromMilliseconds(Number("QueueWaitMilliseconds", 1000, 1, 60000)), timeout,
            Number("FailureThreshold", 5, 1, 100),
            TimeSpan.FromMilliseconds(Number("BreakMilliseconds", 30000, 1, 3600000)),
            Number("ReadMaxAttempts", 2, 1, 3),
            TimeSpan.FromMilliseconds(Number("RetryDelayMilliseconds", 50, 0, 10000)));
    }
}

internal sealed record BillerIsolationSnapshot(long Sends, long Retries, long Failures,
    long CircuitRejections, long QueueRejections, int Active, int Waiting, bool CircuitOpen);

internal sealed class BillerIsolationPolicy(BillerIsolationSettings settings, IClock clock)
{
    private readonly object gate = new();
    private readonly SemaphoreSlim permits = new(settings.MaxConcurrent, settings.MaxConcurrent);
    private int active;
    private int waiting;
    private int consecutiveFailures;
    private bool halfOpenProbe;
    private DateTimeOffset openUntilUtc;
    private long sends;
    private long retries;
    private long failures;
    private long circuitRejections;
    private long queueRejections;

    internal BillerIsolationSettings Settings => settings;

    internal BillerIsolationSnapshot Snapshot
    {
        get
        {
            lock (gate)
            {
                return new(sends, retries, failures, circuitRejections, queueRejections,
                    active, waiting, IsUnavailableNoLock());
            }
        }
    }

    internal bool IsUnavailable
    {
        get { lock (gate) return IsUnavailableNoLock(); }
    }

    internal async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (IsUnavailableNoLock())
            {
                circuitRejections++;
                throw new BillerCircuitOpenException();
            }

            if (permits.Wait(0))
            {
                active++;
                return new Permit(this);
            }

            if (waiting >= settings.MaxQueue)
            {
                queueRejections++;
                throw new BillerQueueFullException();
            }

            waiting++;
        }

        var acquired = false;
        try
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            wait.CancelAfter(settings.QueueWait);
            try
            {
                await permits.WaitAsync(wait.Token);
                acquired = true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lock (gate) queueRejections++;
                throw new BillerQueueFullException();
            }

            lock (gate)
            {
                waiting--;
                active++;
            }

            return new Permit(this);
        }
        finally
        {
            if (!acquired) lock (gate) waiting--;
        }
    }

    internal bool BeginSend(bool retry)
    {
        lock (gate)
        {
            if (IsUnavailableNoLock())
            {
                circuitRejections++;
                throw new BillerCircuitOpenException();
            }

            var probe = consecutiveFailures >= settings.FailureThreshold;
            if (probe) halfOpenProbe = true;
            sends++;
            if (retry) retries++;
            return probe;
        }
    }

    internal void CompleteSend(bool failed, bool probe)
    {
        lock (gate)
        {
            if (failed)
            {
                failures++;
                if (probe || ++consecutiveFailures >= settings.FailureThreshold)
                {
                    consecutiveFailures = settings.FailureThreshold;
                    openUntilUtc = clock.UtcNow + settings.BreakDuration;
                }
            }
            else if (probe || openUntilUtc <= clock.UtcNow)
            {
                consecutiveFailures = 0;
                openUntilUtc = default;
            }

            if (probe) halfOpenProbe = false;
        }
    }

    private bool IsUnavailableNoLock() => openUntilUtc > clock.UtcNow || halfOpenProbe;

    private void Release()
    {
        lock (gate) active--;
        permits.Release();
    }

    private sealed class Permit(BillerIsolationPolicy owner) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) owner.Release();
        }
    }
}

internal sealed class BillerCircuitOpenException() : HttpRequestException("Biller circuit is open.");
internal sealed class BillerQueueFullException() : HttpRequestException("Biller queue is full or wait expired.");

internal sealed class BillerIsolationRegistry(IConfiguration? configuration, IClock clock,
    ElectroCoV1Configuration electro, AquaCoConfiguration aqua, TopUpNetConfiguration topup,
    TestCoConfiguration testco)
{
    internal BillerIsolationPolicy Electro { get; } = new(
        BillerIsolationSettings.Read(configuration, "electroco", electro.Timeout), clock);
    internal BillerIsolationPolicy Aqua { get; } = new(
        BillerIsolationSettings.Read(configuration, "aquaco", aqua.Timeout), clock);
    internal BillerIsolationPolicy TopUp { get; } = new(
        BillerIsolationSettings.Read(configuration, "topupnet", topup.Timeout), clock);
    internal BillerIsolationPolicy TestCo { get; } = new(
        BillerIsolationSettings.Read(configuration, "testco", testco.Timeout), clock);
}

internal sealed class BillerWallClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
