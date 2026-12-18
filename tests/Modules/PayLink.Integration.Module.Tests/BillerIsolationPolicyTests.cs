using System.Net;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class BillerIsolationPolicyTests
{
    [Fact]
    public async Task Repeatable_inquiry_retries_once_but_execution_never_retries()
    {
        var sends = 0;
        var policy = Policy(readMaxAttempts: 2, threshold: 5);
        using var client = Client(policy, (_, _) => Task.FromResult(
            new HttpResponseMessage(Interlocked.Increment(ref sends) is 1 or 3
                ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));

        using var inquiry = new HttpRequestMessage(HttpMethod.Post, "http://biller.test/quote")
        {
            Content = new StringContent("same-body")
        };
        BillerRequestOptions.Mark(inquiry, BillerRequestKind.Inquiry);
        using var inquiryResponse = await client.SendAsync(inquiry);
        Assert.Equal(HttpStatusCode.OK, inquiryResponse.StatusCode);
        Assert.Equal(2, sends);
        Assert.Equal(1, policy.Snapshot.Retries);

        using var execution = new HttpRequestMessage(HttpMethod.Post, "http://biller.test/execute");
        using var executionResponse = await client.SendAsync(execution);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, executionResponse.StatusCode);
        Assert.Equal(3, sends);
        Assert.Equal(1, policy.Snapshot.Retries);
    }

    [Fact]
    public async Task One_open_circuit_does_not_reject_a_healthy_biller()
    {
        var clock = new MutableClock();
        var faulty = Policy(clock: clock, readMaxAttempts: 1, threshold: 2);
        var healthy = Policy(clock: clock, readMaxAttempts: 1, threshold: 2);
        var faulted = true;
        using var badClient = Client(faulty, (_, _) => Task.FromResult(
            new HttpResponseMessage(faulted ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));
        using var goodClient = Client(healthy, (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        for (var i = 0; i < 2; i++)
        {
            using var failed = await badClient.GetAsync("http://bad.test/health");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        }

        await Assert.ThrowsAsync<BillerCircuitOpenException>(() => badClient.GetAsync("http://bad.test/health"));
        var good = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => goodClient.GetAsync("http://good.test/health")));
        Assert.All(good, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        foreach (var response in good) response.Dispose();
        Assert.Equal(0, healthy.Snapshot.CircuitRejections);
        Assert.Equal(1, faulty.Snapshot.CircuitRejections);

        clock.Advance(TimeSpan.FromSeconds(31));
        faulted = false;
        using var probe = await badClient.GetAsync("http://bad.test/health");
        Assert.Equal(HttpStatusCode.OK, probe.StatusCode);
        Assert.False(faulty.Snapshot.CircuitOpen);
    }

    [Fact]
    public async Task Queue_is_bounded_per_biller_and_releases_capacity_after_completion()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var isolated = Policy(maxConcurrent: 1, maxQueue: 1, queueWaitMilliseconds: 10000,
            timeoutMilliseconds: 10000);
        var healthy = Policy(maxConcurrent: 1, maxQueue: 1);
        using var slowClient = Client(isolated, async (_, ct) =>
        {
            await release.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var goodClient = Client(healthy, (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        var first = slowClient.GetAsync("http://slow.test/health");
        await UntilAsync(() => isolated.Snapshot.Active == 1);
        var second = slowClient.GetAsync("http://slow.test/health");
        await UntilAsync(() => isolated.Snapshot.Waiting == 1);
        await Assert.ThrowsAsync<BillerQueueFullException>(() => slowClient.GetAsync("http://slow.test/health"));
        using var healthyResponse = await goodClient.GetAsync("http://healthy.test/health");
        Assert.Equal(HttpStatusCode.OK, healthyResponse.StatusCode);
        Assert.Equal(1, isolated.Snapshot.Waiting);
        Assert.Equal(1, isolated.Snapshot.QueueRejections);

        release.SetResult();
        using var firstResponse = await first;
        using var secondResponse = await second;
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        Assert.Equal(0, isolated.Snapshot.Active);
        Assert.Equal(0, isolated.Snapshot.Waiting);
    }

    [Fact]
    public async Task Execution_timeout_is_per_biller_and_does_not_trigger_an_automatic_resend()
    {
        var executionSends = 0;
        var providerReply = new TaskCompletionSource<HttpResponseMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = Policy(readMaxAttempts: 3);
        var healthy = Policy();
        using var slowClient = Client(slow, async (_, cancellationToken) =>
        {
            Interlocked.Increment(ref executionSends);
            return await providerReply.Task.WaitAsync(cancellationToken);
        });
        using var goodClient = Client(healthy, (_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        using var execution = new HttpRequestMessage(HttpMethod.Post, "http://slow.test/execute");
        var slowResult = slowClient.SendAsync(execution);
        using var healthyResponse = await goodClient.GetAsync("http://healthy.test/health");
        Assert.Equal(HttpStatusCode.OK, healthyResponse.StatusCode);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slowResult);
        Assert.Equal(1, executionSends);
        Assert.Equal(0, slow.Snapshot.Retries);
        Assert.Equal(1, slow.Snapshot.Failures);
        Assert.Equal(0, healthy.Snapshot.Failures);
    }

    private static BillerIsolationPolicy Policy(MutableClock? clock = null, int maxConcurrent = 4,
        int maxQueue = 8, int queueWaitMilliseconds = 500, int readMaxAttempts = 1, int threshold = 5,
        int timeoutMilliseconds = 200) =>
        new(new BillerIsolationSettings(maxConcurrent, maxQueue, TimeSpan.FromMilliseconds(queueWaitMilliseconds),
            TimeSpan.FromMilliseconds(timeoutMilliseconds), threshold, TimeSpan.FromSeconds(30), readMaxAttempts,
            TimeSpan.Zero), clock ?? new MutableClock());

    private static HttpClient Client(BillerIsolationPolicy policy,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new BillerIsolationHandler(policy) { InnerHandler = new DelegateHandler(send) });

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++) await Task.Delay(5);
        Assert.True(condition());
    }

    private sealed class MutableClock : IClock
    {
        public DateTimeOffset UtcNow { get; private set; } = DateTimeOffset.UtcNow;
        internal void Advance(TimeSpan offset) => UtcNow += offset;
    }

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
