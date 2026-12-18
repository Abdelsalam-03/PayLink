namespace PayLink.Fees.Domain;

internal sealed class FeesOptions
{
    public const string SectionName = "PayLink:Fees";

    private static readonly Lazy<TimeZoneInfo> CairoZone = new(ResolveCairoTimeZone);

    public decimal DefaultAgentCommissionRate { get; set; } = 0.40m;

    public static DateOnly GetCairoDate(DateTimeOffset utcInstant)
    {
        var cairoTime = TimeZoneInfo.ConvertTime(utcInstant.ToUniversalTime(), CairoZone.Value);
        return DateOnly.FromDateTime(cairoTime.DateTime);
    }

    private static TimeZoneInfo ResolveCairoTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time");
        }
    }
}
