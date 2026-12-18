using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Fraud.Contracts.DTOs;
using PayLink.Fraud.Domain;

namespace PayLink.Fraud.Tests;

public sealed class EligibilityRuleTests
{
    private static readonly EligibilityFacts Good = new(
        new BlockSnapshot(Guid.NewGuid(), null, null), 0,
        new LimitPolicySnapshot(VerificationLevel.Basic, new Money(5), new Money(10000), new Money(5000), 1),
        0, new Money(100), new Money(102));

    [Fact]
    public void Chain_ReturnsTheFirstRuleThatRejects()
    {
        var chain = EligibilityRule.CreateChain();
        var blocked = Good.Blocks with { SupportBlock = new AccountBlockView(DateTimeOffset.UtcNow, null, "x") };

        Assert.Null(chain.Evaluate(Good));
        Assert.Equal(ErrorCode.AccountBlocked, chain.Evaluate(Good with { Blocks = blocked, RecentAttempts = 5 }));
        Assert.Equal(ErrorCode.VelocityExceeded, chain.Evaluate(Good with { RecentAttempts = 5 }));
        Assert.Equal(ErrorCode.InvalidAmount, chain.Evaluate(Good with { Principal = new Money(4.99m) }));
        Assert.Equal(ErrorCode.LimitExceeded, chain.Evaluate(Good with { UsedToday = 4899 }));
        Assert.Null(chain.Evaluate(Good with { UsedToday = 4898 }));
        Assert.Equal(ErrorCode.LimitExceeded, chain.Evaluate(Good with { Policy = null }));
    }
}
