using Microsoft.Extensions.Configuration;
using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Integration.Infrastructure;

internal sealed record AquaCoConfiguration(ServiceKey? Service, Uri? BaseAddress, TimeSpan Timeout)
{
    internal static AquaCoConfiguration Read(IConfiguration? configuration)
    {
        const string sectionName = "PayLink:Integration:Billers:aquaco";
        var section = configuration?.GetSection(sectionName);
        if (section is null || !section.Exists())
        {
            return new AquaCoConfiguration(null, null, TimeSpan.FromSeconds(10));
        }

        if (!Guid.TryParse(section["BillerId"], out var billerId) || billerId == Guid.Empty ||
            !Guid.TryParse(section["ServiceId"], out var serviceId) || serviceId == Guid.Empty ||
            !Uri.TryCreate(section["BaseUrl"], UriKind.Absolute, out var baseUrl) ||
            baseUrl.Scheme is not ("http" or "https") || baseUrl.Host.Length == 0 || baseUrl.UserInfo.Length != 0 ||
            baseUrl.Query.Length != 0 || baseUrl.Fragment.Length != 0)
        {
            throw new InvalidOperationException($"{sectionName} requires BillerId, ServiceId, and an HTTP(S) BaseUrl.");
        }

        var milliseconds = 10_000;
        if (section["TimeoutMilliseconds"] is { } timeout &&
            (!int.TryParse(timeout, out milliseconds) || milliseconds <= 0))
        {
            throw new InvalidOperationException($"{sectionName}:TimeoutMilliseconds must be a positive integer.");
        }

        return new AquaCoConfiguration(new ServiceKey(billerId, serviceId),
            new Uri(baseUrl.AbsoluteUri.TrimEnd('/') + "/"), TimeSpan.FromMilliseconds(milliseconds));
    }
}
