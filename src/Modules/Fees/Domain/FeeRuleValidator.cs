using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Fees.Contracts.Commands;
using PayLink.Fees.Contracts.DTOs;

namespace PayLink.Fees.Domain;

internal static class FeeRuleValidator
{
    internal static bool IsValid(ServiceKey service) =>
        service.BillerId != Guid.Empty && service.ServiceId != Guid.Empty;

    internal static bool IsValid(FeeRuleDefinition? rule, out string? error)
    {
        switch (rule)
        {
            case null:
                error = "Fee rule definition is required.";
                return false;
            case FixedFeeRule fixedRule:
                if (fixedRule.Fee.Amount < 0 || MoneyMath.RoundAmount(fixedRule.Fee.Amount) != fixedRule.Fee.Amount)
                {
                    error = "Fixed fee must be a non-negative 2-decimal EGP amount.";
                    return false;
                }
                error = null;
                return true;
            case PercentageFeeRule percentageRule:
                if (percentageRule.Rate < 0m || percentageRule.Rate > 1m)
                {
                    error = "Percentage rate must be between 0 and 1.";
                    return false;
                }
                if (percentageRule.MinimumFee.Amount < 0 || MoneyMath.RoundAmount(percentageRule.MinimumFee.Amount) != percentageRule.MinimumFee.Amount)
                {
                    error = "Minimum fee must be a non-negative 2-decimal EGP amount.";
                    return false;
                }
                error = null;
                return true;
            case TieredFeeRule tieredRule:
                if (tieredRule.Tiers.IsDefaultOrEmpty)
                {
                    error = "Tiered rule requires at least one tier.";
                    return false;
                }

                decimal? previousCap = null;
                for (var i = 0; i < tieredRule.Tiers.Length; i++)
                {
                    var tier = tieredRule.Tiers[i];
                    if (tier.Fee.Amount < 0 || MoneyMath.RoundAmount(tier.Fee.Amount) != tier.Fee.Amount)
                    {
                        error = "Tier fee must be a non-negative 2-decimal EGP amount.";
                        return false;
                    }

                    var isLast = i == tieredRule.Tiers.Length - 1;
                    if (!isLast && tier.MaximumPrincipalInclusive is null)
                    {
                        error = "Only the final tier may have a null upper bound.";
                        return false;
                    }

                    if (isLast && tier.MaximumPrincipalInclusive is not null)
                    {
                        error = "The final tier must be unbounded (null upper bound).";
                        return false;
                    }

                    if (tier.MaximumPrincipalInclusive is not null)
                    {
                        var cap = tier.MaximumPrincipalInclusive.Value.Amount;
                        if (cap <= 0 || (previousCap is not null && cap <= previousCap.Value))
                        {
                            error = "Tier caps must be positive and strictly increasing.";
                            return false;
                        }
                        previousCap = cap;
                    }
                }

                error = null;
                return true;
            default:
                error = "Unsupported fee rule kind.";
                return false;
        }
    }

    internal static bool IsValid(SetPromotionCommand command, out string? error)
    {
        if (command.BillerId == Guid.Empty)
        {
            error = "BillerId is required.";
            return false;
        }
        if (command.StartsOn > command.EndsOnInclusive)
        {
            error = "StartsOn cannot be after EndsOnInclusive.";
            return false;
        }
        if (command.ExpectedVersion is < 0)
        {
            error = "ExpectedVersion cannot be negative.";
            return false;
        }

        error = null;
        return true;
    }

    internal static bool IsValid(RecordCommissionCommand command, out string? error)
    {
        if (string.IsNullOrWhiteSpace(command.PaymentReference) || string.IsNullOrWhiteSpace(command.OperationKey.Value))
        {
            error = "PaymentReference and OperationKey are required.";
            return false;
        }
        if (command.AgentAccountId == Guid.Empty)
        {
            error = "AgentAccountId is required.";
            return false;
        }
        if (command.AgreedRate < 0m || command.AgreedRate > 1m)
        {
            error = "AgreedRate must be between 0 and 1.";
            return false;
        }
        var expectedAmount = CommissionMath.Calculate(command.FeeBase, command.AgreedRate);
        if (command.Amount != expectedAmount)
        {
            error = "Commission Amount must equal rounded FeeBase * AgreedRate.";
            return false;
        }

        error = null;
        return true;
    }
}
