using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PayLink.Integration.Infrastructure;

internal static class ElectroCoV2Signer
{
    internal static async Task SignAsync(HttpRequestMessage request, string key, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("The ElectroCo request URI is missing.");
        var body = request.Content is null ? Array.Empty<byte>() :
            await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var bodyHash = Convert.ToHexStringLower(SHA256.HashData(body));
        var signed = Encoding.UTF8.GetBytes($"{request.Method.Method.ToUpperInvariant()}\n{uri.PathAndQuery}\n" +
            $"{timestamp}\n{bodyHash}");
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), signed));
        request.Headers.Add("X-ElectroCo-Timestamp", timestamp);
        request.Headers.Add("X-ElectroCo-Signature", signature);
    }
}
