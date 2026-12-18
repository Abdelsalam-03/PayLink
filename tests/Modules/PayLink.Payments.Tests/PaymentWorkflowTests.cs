using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Payments.Tests;

public sealed class PaymentWorkflowTests
{
    [PostgresFact] // HC1
    public async Task ConcurrentDuplicates_MakeOnePaymentAndOneHold()
    {
        await using var world = await PaymentWorld.CreateAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => world.ConfirmAsync("same-key")));

        Assert.All(results, r => Assert.True(r.IsSuccess));
        Assert.Single(results.Select(r => r.Value!.PaymentReference).Distinct());
        Assert.Equal(1, world.Holds);
        Assert.Equal(ErrorCode.IdempotencyConflict, (await world.ConfirmAsync("same-key", 200)).Error);
    }

    [PostgresFact] // HC3
    public async Task Refusal_ReleasesTheHoldOnce()
    {
        await using var world = await PaymentWorld.CreateAsync();
        world.LiveOutcome = BillerOutcome.Refused;
        var reference = (await world.ConfirmAsync("k1")).Value!.PaymentReference!;

        await world.DispatchAsync(reference);
        await world.ObserveAsync(reference, BillerOutcome.Refused);

        Assert.Equal(PaymentStatus.Refunded, (await world.GetAsync(reference)).Status);
        Assert.Equal((1, 0), (world.Releases, world.Captures));
    }

    [PostgresFact] // HC4
    public async Task SimultaneousPayments_CannotSpendTheSameMoney()
    {
        await using var world = await PaymentWorld.CreateAsync();
        world.Balance = 150;

        var results = await Task.WhenAll(world.ConfirmAsync("a"), world.ConfirmAsync("b"));

        Assert.Single(results, r => r.IsSuccess);
        Assert.Single(results, r => r.Error == ErrorCode.InsufficientFunds);
        Assert.Equal(1, world.Holds);
        var rejected = results.Single(r => !r.IsSuccess).Value!;
        Assert.Equal(PaymentStatus.Rejected, rejected.Status);
    }

    [PostgresFact]
    public async Task NoAnswer_StaysUnknownAndHeld_ThenLateConfirmationCapturesOnce()
    {
        await using var world = await PaymentWorld.CreateAsync();
        var reference = (await world.ConfirmAsync("k1")).Value!.PaymentReference!;

        await world.DispatchAsync(reference);
        await world.DispatchAsync(reference); // a redelivered job must not send again

        Assert.Equal(PaymentStatus.Unknown, (await world.GetAsync(reference)).Status);
        Assert.Equal((1, 1, 0), (world.Sends, world.StatusSchedules, world.Releases));

        await world.ObserveAsync(reference, BillerOutcome.Confirmed);
        await world.ObserveAsync(reference, BillerOutcome.Confirmed);
        await world.ObserveAsync(reference, BillerOutcome.Refused);

        Assert.Equal(PaymentStatus.Completed, (await world.GetAsync(reference)).Status);
        Assert.Equal((1, 0), (world.Captures, world.Releases));
    }

    [PostgresFact]
    public async Task AuditFailure_RollsEverythingBack_AndTheKeyCanBeRetried()
    {
        await using var world = await PaymentWorld.CreateAsync();
        world.FailAudit = true;

        Assert.Equal(ErrorCode.TransientInfrastructureError, (await world.ConfirmAsync("k1")).Error);

        world.FailAudit = false;
        Assert.True((await world.ConfirmAsync("k1")).IsSuccess);
    }

    [PostgresFact]
    public async Task SixthAttemptInAMinute_IsRejectedAndBlocksTheAccount()
    {
        await using var world = await PaymentWorld.CreateAsync();
        for (var i = 0; i < 5; i++)
        {
            Assert.True((await world.ConfirmAsync($"k{i}", 10)).IsSuccess);
        }

        Assert.Equal(ErrorCode.VelocityExceeded, (await world.ConfirmAsync("k5", 10)).Error);
        Assert.Equal(ErrorCode.AccountBlocked, (await world.ConfirmAsync("k6", 10)).Error);
        Assert.Equal(ErrorCode.VelocityExceeded, (await world.ConfirmAsync("k5", 10)).Error);
    }

    [PostgresFact]
    public async Task DailyLimit_CountsHeldPayments()
    {
        await using var world = await PaymentWorld.CreateAsync();
        world.Balance = 20000;

        Assert.True((await world.ConfirmAsync("a", 3000)).IsSuccess);
        Assert.Equal(ErrorCode.LimitExceeded, (await world.ConfirmAsync("b", 2000)).Error);
    }
}
