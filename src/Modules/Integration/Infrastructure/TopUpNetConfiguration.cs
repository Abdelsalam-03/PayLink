using Microsoft.Extensions.Configuration;
using PayLink.BuildingBlocks.Contracts.Common;

namespace PayLink.Integration.Infrastructure;

internal sealed record TopUpNetConfiguration(ServiceKey? Service, Uri? BaseAddress, TimeSpan Timeout,
    string? CallbackSecret, TimeSpan ConfirmationDeadline = default)
{
    internal static TopUpNetConfiguration Read(IConfiguration? configuration)
    {
        const string sectionName = "PayLink:Integration:Billers:topupnet";
        var section = configuration?.GetSection(sectionName);
        if (section is null || !section.Exists())
        {
            return new(null, null, TimeSpan.FromSeconds(10), null, TimeSpan.FromMinutes(10));
        }

        if (!Guid.TryParse(section["BillerId"], out var billerId) || billerId == Guid.Empty ||
            !Guid.TryParse(section["ServiceId"], out var serviceId) || serviceId == Guid.Empty ||
            !Uri.TryCreate(section["BaseUrl"], UriKind.Absolute, out var url) ||
            url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0 ||
            url.Query.Length != 0 || url.Fragment.Length != 0 ||
            string.IsNullOrWhiteSpace(section["CallbackSecret"]))
        {
            throw new InvalidOperationException($"{sectionName} requires IDs, an HTTP(S) BaseUrl, and CallbackSecret.");
        }

        var milliseconds = 10_000;
        if (section["TimeoutMilliseconds"] is { } timeout &&
            (!int.TryParse(timeout, out milliseconds) || milliseconds <= 0))
        {
            throw new InvalidOperationException($"{sectionName}:TimeoutMilliseconds must be positive.");
        }

        var confirmationMilliseconds = 600_000;
        if (section["ConfirmationDeadlineMilliseconds"] is { } confirmation &&
            (!int.TryParse(confirmation, out confirmationMilliseconds) || confirmationMilliseconds <= 0))
        {
            throw new InvalidOperationException($"{sectionName}:ConfirmationDeadlineMilliseconds must be positive.");
        }

        return new(new ServiceKey(billerId, serviceId), new Uri(url.AbsoluteUri.TrimEnd('/') + "/"),
            TimeSpan.FromMilliseconds(milliseconds), section["CallbackSecret"],
            TimeSpan.FromMilliseconds(confirmationMilliseconds));
    }
}
