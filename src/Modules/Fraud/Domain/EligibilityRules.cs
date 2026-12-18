using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Fraud.Contracts.DTOs;

namespace PayLink.Fraud.Domain;

internal static class CairoTime
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");

    public static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Zone).DateTime);
}

internal static class VelocityPolicy
{
    public const int MaximumAttempts = 5;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan BlockDuration = TimeSpan.FromMinutes(10);
}

internal sealed record EligibilityFacts(
    BlockSnapshot Blocks,
    int RecentAttempts,
    LimitPolicySnapshot? Policy,
    decimal UsedToday,
    Money Principal,
    Money Total);

/// <summary>Chain of Responsibility: each rule rejects, or passes the facts to the next one.</summary>
internal abstract class EligibilityRule
{
    private EligibilityRule? next;

    public EligibilityRule Then(EligibilityRule rule)
    {
        next = rule;
        return rule;
    }

    public ErrorCode? Evaluate(EligibilityFacts facts) => Check(facts) ?? next?.Evaluate(facts);

    protected abstract ErrorCode? Check(EligibilityFacts facts);

    public static EligibilityRule CreateChain()
    {
        var first = new BlockRule();
        first.Then(new VelocityRule()).Then(new SinglePaymentRule()).Then(new DailyLimitRule());
        return first;
    }
}

internal sealed class BlockRule : EligibilityRule
{
    protected override ErrorCode? Check(EligibilityFacts facts) =>
        facts.Blocks.SupportBlock is not null || facts.Blocks.AutomaticBlock is not null
            ? ErrorCode.AccountBlocked
            : null;
}

internal sealed class VelocityRule : EligibilityRule
{
    protected override ErrorCode? Check(EligibilityFacts facts) =>
        facts.RecentAttempts >= VelocityPolicy.MaximumAttempts ? ErrorCode.VelocityExceeded : null;
}

internal sealed class SinglePaymentRule : EligibilityRule
{
    protected override ErrorCode? Check(EligibilityFacts facts)
    {
        if (facts.Policy is null)
        {
            return ErrorCode.LimitExceeded;
        }

        var amount = facts.Principal.Amount;
        return amount < facts.Policy.MinimumPrincipal.Amount || amount > facts.Policy.MaximumPrincipal.Amount
            ? ErrorCode.InvalidAmount
            : null;
    }
}

internal sealed class DailyLimitRule : EligibilityRule
{
    protected override ErrorCode? Check(EligibilityFacts facts) =>
        facts.UsedToday + facts.Total.Amount > facts.Policy!.DailyTotalLimit.Amount ? ErrorCode.LimitExceeded : null;
}
