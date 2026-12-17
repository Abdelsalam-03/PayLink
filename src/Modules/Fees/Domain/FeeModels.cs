using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Fees.Contracts.DTOs;

namespace PayLink.Fees.Domain;

internal static class MoneyMath
{
    internal static decimal RoundAmount(decimal amount) =>
        decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    internal static Money Round(Money money) => new(RoundAmount(money.Amount));
}

internal static class CommissionMath
{
    internal static Money Calculate(Money feeBase, decimal agreedRate) =>
        new(MoneyMath.RoundAmount(feeBase.Amount * agreedRate));
}

internal sealed record StoredFeeRule(
    Guid RuleId,
    ServiceKey Service,
    FeeRuleDefinition Rule,
    bool IsActive,
    long Version,
    long Revision)
{
    internal FeeRuleSnapshot ToSnapshot() => new(RuleId, Service, Rule, IsActive, Version);
}

internal sealed record StoredPromotion(
    Guid PromotionId,
    Guid BillerId,
    DateOnly StartsOn,
    DateOnly EndsOnInclusive,
    long Version,
    long Revision)
{
    internal bool IsActiveAt(DateTimeOffset utcInstant)
    {
        var cairoDate = FeesOptions.GetCairoDate(utcInstant);
        return cairoDate >= StartsOn && cairoDate <= EndsOnInclusive;
    }

    internal PromotionSnapshot ToSnapshot() =>
        new(PromotionId, BillerId, StartsOn, EndsOnInclusive, Version);
}
