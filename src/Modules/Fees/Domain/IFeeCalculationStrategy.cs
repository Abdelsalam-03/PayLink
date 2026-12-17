using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Fees.Domain;

internal interface IFeeCalculationStrategy
{
    Money Calculate(Money principal);
}
