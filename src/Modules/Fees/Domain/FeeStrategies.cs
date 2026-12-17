using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Fees.Contracts.DTOs;

namespace PayLink.Fees.Domain;

internal sealed class FixedFeeStrategy(FixedFeeRule definition) : IFeeCalculationStrategy
{
    public Money Calculate(Money principal) => MoneyMath.Round(definition.Fee);
}

internal sealed class PercentageFeeStrategy(PercentageFeeRule definition) : IFeeCalculationStrategy
{
    public Money Calculate(Money principal)
    {
        var computed = MoneyMath.RoundAmount(principal.Amount * definition.Rate);
        var minimum = MoneyMath.RoundAmount(definition.MinimumFee.Amount);
        return new Money(Math.Max(computed, minimum));
    }
}

internal sealed class TieredFeeStrategy(TieredFeeRule definition) : IFeeCalculationStrategy
{
    public Money Calculate(Money principal)
    {
        foreach (var tier in definition.Tiers)
        {
            if (tier.MaximumPrincipalInclusive is null || principal.Amount <= tier.MaximumPrincipalInclusive.Value.Amount)
            {
                return MoneyMath.Round(tier.Fee);
            }
        }

        throw new InvalidOperationException("Tiered fee rule must end with an unbounded tier.");
    }
}

internal static class FeeStrategyResolver
{
    internal static IFeeCalculationStrategy Resolve(FeeRuleDefinition definition) => definition switch
    {
        FixedFeeRule fixedRule => new FixedFeeStrategy(fixedRule),
        PercentageFeeRule percentageRule => new PercentageFeeStrategy(percentageRule),
        TieredFeeRule tieredRule => new TieredFeeStrategy(tieredRule),
        _ => throw new ArgumentOutOfRangeException(nameof(definition), "Unsupported fee rule kind.")
    };

    internal static Money Calculate(FeeRuleDefinition definition, Money principal) =>
        Resolve(definition).Calculate(principal);
}
