using Microsoft.Extensions.Configuration;
using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Integration.Infrastructure;

internal sealed record ElectroCoV1Configuration(ServiceKey? Service, Uri? BaseAddress, TimeSpan Timeout,
    int ApiVersion = 1, string? SigningKey = null)
{
    private const int DefaultTimeoutMilliseconds = 10_000;

    internal static ElectroCoV1Configuration Read(IConfiguration? configuration)
    {
        const string sectionName = "PayLink:Integration:Billers:electroco";
        var section = configuration?.GetSection(sectionName);
        if (section is null || !section.Exists())
        {
            return new ElectroCoV1Configuration(null, null, TimeSpan.FromMilliseconds(DefaultTimeoutMilliseconds));
        }

        if (!Guid.TryParse(section["BillerId"], out var billerId) || billerId == Guid.Empty ||
            !Guid.TryParse(section["ServiceId"], out var serviceId) || serviceId == Guid.Empty ||
            !Uri.TryCreate(section["BaseUrl"], UriKind.Absolute, out var baseUrl) ||
            baseUrl.Scheme is not ("http" or "https") || baseUrl.Host.Length == 0 || baseUrl.UserInfo.Length != 0 ||
            baseUrl.Query.Length != 0 || baseUrl.Fragment.Length != 0)
        {
            throw new InvalidOperationException($"{sectionName} requires BillerId, ServiceId, and an HTTP(S) BaseUrl.");
        }

        var milliseconds = DefaultTimeoutMilliseconds;
        if (section["TimeoutMilliseconds"] is { } timeout &&
            (!int.TryParse(timeout, out milliseconds) || milliseconds <= 0))
        {
            throw new InvalidOperationException($"{sectionName}:TimeoutMilliseconds must be a positive integer.");
        }

        var version = 1;
        if (section["ApiVersion"] is { } rawVersion &&
            (!int.TryParse(rawVersion, out version) || version is not (1 or 2)))
            throw new InvalidOperationException($"{sectionName}:ApiVersion must be 1 or 2.");
        var signingKey = section["SigningKey"];
        if (version == 2 && (string.IsNullOrWhiteSpace(signingKey) ||
            System.Text.Encoding.UTF8.GetByteCount(signingKey) < 16))
            throw new InvalidOperationException($"{sectionName}:SigningKey must contain at least 16 UTF-8 bytes for v2.");

        var address = new Uri(baseUrl.AbsoluteUri.TrimEnd('/') + "/");
        return new ElectroCoV1Configuration(new ServiceKey(billerId, serviceId), address,
            TimeSpan.FromMilliseconds(milliseconds), version, version == 2 ? signingKey : null);
    }
}
