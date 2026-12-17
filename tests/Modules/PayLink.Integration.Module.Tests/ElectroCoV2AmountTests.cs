using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class ElectroCoV2AmountTests
{
    [Fact]
    public void Exact_piaster_conversion_round_trips_without_changing_canonical_egp()
    {
        var original = new Money(352.50m);

        Assert.True(ElectroCoV2Amount.TryToPiasters(original, out var piasters));
        Assert.Equal(35_250L, piasters);
        Assert.True(ElectroCoV2Amount.TryToEgp(piasters, out var restored));
        Assert.Equal(original, restored);
        Assert.Equal("EGP", restored.Currency);
    }

    [Theory]
    [InlineData("352.501")]
    [InlineData("0")]
    [InlineData("92233720368547758.08")]
    public void Execution_rejects_values_that_cannot_be_positive_integer_piasters(string raw)
    {
        Assert.False(ElectroCoV2Amount.TryToPiasters(new Money(decimal.Parse(raw,
            System.Globalization.CultureInfo.InvariantCulture)), out _));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void Provider_response_rejects_nonpositive_piasters(long amount)
    {
        Assert.False(ElectroCoV2Amount.TryToEgp(amount, out _));
    }
}
