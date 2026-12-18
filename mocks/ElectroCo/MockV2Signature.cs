using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PayLink.Mock.ElectroCo;

internal static class MockV2Signature
{
    internal static async Task<bool> VerifyAsync(HttpRequest request, string key, CancellationToken cancellationToken)
    {
        var timestamp = request.Headers["X-ElectroCo-Timestamp"].ToString();
        var supplied = request.Headers["X-ElectroCo-Signature"].ToString();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            supplied.Length != 64 || supplied.Any(ch => !Uri.IsHexDigit(ch) || char.IsUpper(ch)) ||
            seconds < now - 300 || seconds > now + 300)
            return false;

        request.EnableBuffering();
        using var stream = new MemoryStream();
        await request.Body.CopyToAsync(stream, cancellationToken);
        request.Body.Position = 0;
        if (stream.Length > 65_536) return false;

        var bodyHash = Convert.ToHexStringLower(SHA256.HashData(stream.ToArray()));
        var canonical = $"{request.Method.ToUpperInvariant()}\n{request.Path}{request.QueryString}\n" +
            $"{timestamp}\n{bodyHash}";
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(canonical));
        return CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(supplied));
    }
}
