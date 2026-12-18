using System.Collections.Immutable;
using System.Text.Json.Serialization;
using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Fees.Contracts.DTOs;

public sealed record PricingQuote(
    Money Principal,
    Money Fee,
    Money Total,
    decimal? AgentRate,
    Money? AgentCommission,
    Guid RuleId,
    long RuleVersion,
    Guid? PromotionId,
    long? PromotionVersion,
    long PricingVersion,
    DateTimeOffset EvaluatedAtUtc);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(FixedFeeRule), "fixed")]
[JsonDerivedType(typeof(PercentageFeeRule), "percentage")]
[JsonDerivedType(typeof(TieredFeeRule), "tiered")]
public abstract record FeeRuleDefinition;

public sealed record FixedFeeRule(Money Fee) : FeeRuleDefinition;

public sealed record PercentageFeeRule(decimal Rate, Money MinimumFee) : FeeRuleDefinition;

// A null cap represents the final unbounded tier.
public sealed record FeeTier(Money? MaximumPrincipalInclusive, Money Fee);

public sealed record TieredFeeRule(ImmutableArray<FeeTier> Tiers) : FeeRuleDefinition;

public sealed record FeeRuleSnapshot(
    Guid RuleId, ServiceKey Service, FeeRuleDefinition Rule, bool IsActive, long Version);

public sealed record PromotionSnapshot(
    Guid PromotionId, Guid BillerId, DateOnly StartsOn, DateOnly EndsOnInclusive, long Version);

public sealed record CommissionRecord(
    Guid CommissionId,
    string PaymentReference,
    Guid AgentAccountId,
    Money FeeBase,
    decimal AgreedRate,
    Money Amount,
    OperationKey OperationKey,
    DateTimeOffset RecordedAtUtc);
