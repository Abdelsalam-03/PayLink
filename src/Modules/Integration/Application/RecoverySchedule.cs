using System.Security.Cryptography;
using System.Text;

namespace PayLink.Integration.Application;

internal static class RecoverySchedule
{
    internal static readonly TimeSpan[] StatusOffsets =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    internal static DateTimeOffset StatusDue(DateTimeOffset unknownSinceUtc, int slot) =>
        unknownSinceUtc.ToUniversalTime() + StatusOffsets[slot - 1];

    internal static string StatusKey(string paymentReference, DateTimeOffset unknownSinceUtc, int slot) =>
        $"integration:status:{Hash(paymentReference)}:{unknownSinceUtc.ToUniversalTime().Ticks}:{slot}";

    internal static string ConfirmationKey(string paymentReference) =>
        $"integration:confirmation:{Hash(paymentReference)}";

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
