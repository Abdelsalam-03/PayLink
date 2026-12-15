using System.Collections.Immutable;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Fees.Contracts.Commands;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Domain;
using PayLink.Fees.Infrastructure;

namespace PayLink.Fees.Tests;

public sealed class FeeStrategyTests
{
    private static readonly Guid BillerId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly ServiceKey ElectricityService = new(BillerId, Guid.Parse("20000000-0000-0000-0000-000000000002"));

    [Fact]
    public void FixedFeeStrategy_ReturnsConfiguredExactDecimalAmount()
    {
        var rule = new FixedFeeRule(new Money(2.50m));
        var fee = FeeStrategyResolver.Calculate(rule, new Money(350.00m));
        Assert.Equal(2.50m, fee.Amount);
    }

    [Theory]
    [InlineData(50.00, 1.00)]
    [InlineData(100.00, 1.50)]
    [InlineData(123.45, 1.85)]
    [InlineData(123.67, 1.86)]
    public void PercentageFeeStrategy_AppliesMinimumAndAwayFromZeroRounding(decimal principal, decimal expectedFee)
    {
        var rule = new PercentageFeeRule(0.015m, new Money(1.00m));
        var fee = FeeStrategyResolver.Calculate(rule, new Money(principal));
        Assert.Equal(expectedFee, fee.Amount);
    }

    [Theory]
    [InlineData(5.00, 2.00)]
    [InlineData(200.00, 2.00)]
    [InlineData(200.01, 4.00)]
    [InlineData(1000.00, 4.00)]
    public void TieredFeeStrategy_MatchesInclusiveBoundaries(decimal principal, decimal expectedFee)
    {
        var rule = new TieredFeeRule([
            new FeeTier(new Money(200.00m), new Money(2.00m)),
            new FeeTier(null, new Money(4.00m))
        ]);

        var fee = FeeStrategyResolver.Calculate(rule, new Money(principal));
        Assert.Equal(expectedFee, fee.Amount);
    }

    [Fact]
    public void CairoDate_HandlesUtcBoundaryCrossingMidnightIntoNextCairoDay()
    {
        // 2026-12-01 22:30 UTC == 2026-12-02 00:30 Africa/Cairo (UTC+2)
        var utc = new DateTimeOffset(2026, 12, 1, 22, 30, 0, TimeSpan.Zero);
        var cairoDate = FeesOptions.GetCairoDate(utc);
        Assert.Equal(new DateOnly(2026, 12, 2), cairoDate);

        var promotion = new StoredPromotion(
            Guid.NewGuid(),
            BillerId,
            new DateOnly(2026, 12, 2),
            new DateOnly(2026, 12, 5),
            Version: 1,
            Revision: 10);

        Assert.True(promotion.IsActiveAt(utc));
        Assert.False(promotion.IsActiveAt(new DateTimeOffset(2026, 12, 1, 21, 59, 59, TimeSpan.Zero)));
        Assert.True(promotion.IsActiveAt(new DateTimeOffset(2026, 12, 5, 21, 59, 59, TimeSpan.Zero)));
        Assert.False(promotion.IsActiveAt(new DateTimeOffset(2026, 12, 5, 22, 0, 0, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData(2.50, 0.40, 1.00)]
    [InlineData(0.00, 0.40, 0.00)]
    [InlineData(1.85, 0.40, 0.74)]
    [InlineData(1.01, 0.40, 0.40)]
    [InlineData(1.02, 0.40, 0.41)]
    public void CommissionMath_UsesExactDecimalAwayFromZeroRounding(decimal feeBase, decimal rate, decimal expected)
    {
        var commission = CommissionMath.Calculate(new Money(feeBase), rate);
        Assert.Equal(expected, commission.Amount);
    }

    [Fact]
    public void Validator_RejectsInvalidRulesAndPromotions()
    {
        Assert.False(FeeRuleValidator.IsValid(new PercentageFeeRule(1.01m, new Money(1m)), out _));
        Assert.False(FeeRuleValidator.IsValid(new PercentageFeeRule(-0.01m, new Money(1m)), out _));
        Assert.False(FeeRuleValidator.IsValid(new TieredFeeRule([]), out _));
        Assert.False(FeeRuleValidator.IsValid(new TieredFeeRule([
            new FeeTier(null, new Money(2m)),
            new FeeTier(new Money(200m), new Money(4m))
        ]), out _));
        Assert.False(FeeRuleValidator.IsValid(new TieredFeeRule([
            new FeeTier(new Money(200m), new Money(2m)),
            new FeeTier(new Money(200m), new Money(4m)),
            new FeeTier(null, new Money(6m))
        ]), out _));
        Assert.False(FeeRuleValidator.IsValid(new TieredFeeRule([
            new FeeTier(new Money(200m), new Money(2m))
        ]), out _));
        Assert.True(FeeRuleValidator.IsValid(new TieredFeeRule([
            new FeeTier(new Money(200m), new Money(2m)),
            new FeeTier(null, new Money(4m))
        ]), out _));

        var invalidPromo = new SetPromotionCommand(
            new(Guid.NewGuid(), BuildingBlocks.Contracts.Identity.ActorRole.Administrator, "corr"),
            BillerId,
            new DateOnly(2026, 12, 10),
            new DateOnly(2026, 12, 5),
            null);
        Assert.False(FeeRuleValidator.IsValid(invalidPromo, out _));
        Assert.True(FeeRuleValidator.IsValid(ElectricityService));
    }

    [Fact]
    public void PostgresFeesRepository_DeserializesRuleDefinition_WhenPostgresJsonbReordersKindProperty()
    {
        const string fixedJson = """{"Fee":{"Amount":2.50,"Currency":"EGP"},"kind":"fixed"}""";
        const string percentageJson = """{"Rate":0.015,"MinimumFee":{"Amount":1.00,"Currency":"EGP"},"kind":"percentage"}""";
        const string tieredJson = """{"Tiers":[{"Fee":{"Amount":2.00,"Currency":"EGP"},"MaximumPrincipalInclusive":{"Amount":200.00,"Currency":"EGP"}},{"Fee":{"Amount":4.00,"Currency":"EGP"},"MaximumPrincipalInclusive":null}],"kind":"tiered"}""";

        var fixedRule = Assert.IsType<FixedFeeRule>(PostgresFeesRepository.DeserializeRuleDefinition(fixedJson));
        Assert.Equal(2.50m, fixedRule.Fee.Amount);

        var pctRule = Assert.IsType<PercentageFeeRule>(PostgresFeesRepository.DeserializeRuleDefinition(percentageJson));
        Assert.Equal(0.015m, pctRule.Rate);

        var tieredRule = Assert.IsType<TieredFeeRule>(PostgresFeesRepository.DeserializeRuleDefinition(tieredJson));
        Assert.Equal(2, tieredRule.Tiers.Length);
    }
}
