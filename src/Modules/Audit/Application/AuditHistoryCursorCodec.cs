using System.Globalization;
using System.Text;

namespace PayLink.Audit.Application;

internal readonly record struct AuditHistoryCursor(DateTimeOffset OccurredAtUtc, Guid AuditId);

internal static class AuditHistoryCursorCodec
{
    internal static bool TryDecode(string? value, out AuditHistoryCursor? cursor)
    {
        cursor = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var base64 = value.Replace('-', '+').Replace('_', '/');
        base64 += new string('=', (4 - base64.Length % 4) % 4);
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return false;
        }

        var parts = Encoding.UTF8.GetString(bytes).Split(':');
        if (parts.Length != 2
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks < DateTime.MinValue.Ticks
            || ticks > DateTime.MaxValue.Ticks
            || !Guid.TryParseExact(parts[1], "N", out var auditId))
        {
            return false;
        }

        cursor = new AuditHistoryCursor(
            new DateTimeOffset(new DateTime(ticks, DateTimeKind.Utc)),
            auditId);
        return true;
    }

    internal static string Encode(DateTimeOffset occurredAtUtc, Guid auditId)
    {
        var value = string.Create(CultureInfo.InvariantCulture,
            $"{occurredAtUtc.UtcDateTime.Ticks}:{auditId:N}");
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
