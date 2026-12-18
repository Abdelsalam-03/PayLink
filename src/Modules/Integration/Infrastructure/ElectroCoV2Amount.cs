using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Integration.Infrastructure;

internal static class ElectroCoV2Amount
{
    internal static bool TryToPiasters(Money principal, out long piasters)
    {
        piasters = default;
        try
        {
            var scaled = checked(principal.Amount * 100m);
            if (scaled <= 0 || scaled != decimal.Truncate(scaled) || scaled > long.MaxValue)
                return false;

            piasters = decimal.ToInt64(scaled);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    internal static bool TryToEgp(long? piasters, out Money principal)
    {
        principal = default;
        if (piasters is null or <= 0)
            return false;

        principal = new Money(piasters.Value / 100m);
        return true;
    }
}
