using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.Audit.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.AccountsWallet.Domain;

internal sealed record AccountRecord(
    Guid AccountId,
    ActorRole Role,
    string Name,
    string MobileNumber,
    string PasswordHash,
    bool IsActive,
    bool IsBlocked,
    VerificationLevel VerificationLevel,
    bool MobileVerified,
    decimal DailyLimit,
    string? PushContactReference,
    string? ProtectedContactReference,
    string? MobileCodeHash,
    DateTimeOffset? MobileCodeExpiresAtUtc,
    int MobileCodeAttempts,
    long Version,
    DateTimeOffset CreatedAtUtc)
{
    internal AccountSnapshot ToSnapshot() => new(
        AccountId,
        Role,
        IsActive && !IsBlocked,
        VerificationLevel,
        MobileVerified,
        MobileNumber,
        PushContactReference,
        ProtectedContactReference,
        Version);
}

internal sealed record WalletRecord(Guid WalletId, Guid OwnerAccountId, long Version);

internal sealed record VerificationRequestRecord(
    Guid VerificationRequestId,
    Guid AccountId,
    string ProtectedDocumentReference,
    VerificationRequestStatus Status,
    string? Reason,
    DateTimeOffset CreatedAtUtc);

internal sealed record HoldRecord(
    Guid HoldId,
    string PaymentReference,
    Guid WalletId,
    decimal Amount,
    HoldStatus Status,
    DateTimeOffset CreatedAtUtc,
    long Version,
    string OperationKey);

internal sealed record WalletOperationRecord(
    string OperationKey,
    string OperationType,
    string RequestHash,
    Guid TransactionId,
    string CorrelationId,
    string? ResultJson);

internal sealed record LedgerTransfer(
    Guid MovementId,
    string? PaymentReference,
    FinancialAccountReference Sender,
    Guid? SenderWalletId,
    FinancialAccountReference Receiver,
    Guid? ReceiverWalletId,
    decimal Amount,
    string Purpose,
    DateTimeOffset OccurredAtUtc,
    ActorContext Actor,
    string ResultingStatus);

internal static class AccountLimits
{
    internal const decimal BasicDaily = 5_000m;
    internal const decimal VerifiedDaily = 30_000m;
    internal const decimal MinimumPayment = 5m;
    internal const decimal MaximumPayment = 10_000m;
    internal static readonly TimeSpan MobileCodeLifetime = TimeSpan.FromMinutes(10);
    internal const int MaximumMobileCodeAttempts = 5;
    internal static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromHours(1);
}

internal static class PasswordDigest
{
    private const int Iterations = 210_000;
    private const int SaltLength = 16;
    private const int HashLength = 32;

    internal static string Create(string secret)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            secret,
            salt,
            Iterations,
            HashAlgorithmName.SHA256,
            HashLength);
        return $"PBKDF2-SHA256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    internal static bool Verify(string secret, string? digest)
    {
        var parts = digest?.Split('$');
        if (parts is not { Length: 4 }
            || parts[0] != "PBKDF2-SHA256"
            || !int.TryParse(parts[1], out var iterations)
            || iterations is < 100_000 or > 1_000_000)
        {
            return false;
        }

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length != SaltLength || expected.Length != HashLength)
        {
            return false;
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(
            secret,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            HashLength);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    internal static string CreateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    internal static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

internal static class SystemFinancialAccounts
{
    internal static readonly Guid FundingClearing = Guid.Parse("73b992ad-1fa4-41d9-9917-29455d05589f");
    internal static readonly Guid FeeRevenue = Guid.Parse("ea6b06b4-c5a4-4d60-a823-6772b3562a51");
}

internal readonly record struct MovementHistoryCursor(DateTimeOffset OccurredAtUtc, Guid MovementId);

internal static class MovementHistoryCursorCodec
{
    internal static bool TryDecode(string? value, out MovementHistoryCursor? cursor)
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
            || !Guid.TryParseExact(parts[1], "N", out var movementId))
        {
            return false;
        }

        cursor = new MovementHistoryCursor(
            new DateTimeOffset(new DateTime(ticks, DateTimeKind.Utc)),
            movementId);
        return true;
    }

    internal static string Encode(DateTimeOffset occurredAtUtc, Guid movementId)
    {
        var value = string.Create(CultureInfo.InvariantCulture,
            $"{occurredAtUtc.UtcDateTime.Ticks}:{movementId:N}");
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
