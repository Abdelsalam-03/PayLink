using PayLink.AccountsWallet.Domain;
using PayLink.AccountsWallet.Contracts.DTOs;

namespace PayLink.AccountsWallet.Tests;

public sealed class AccountsWalletDomainTests
{
    [Fact]
    public void Password_digest_verifies_correct_secret_and_rejects_wrong_secret()
    {
        var digest = PasswordDigest.Create("correct-secret");

        Assert.True(PasswordDigest.Verify("correct-secret", digest));
        Assert.False(PasswordDigest.Verify("wrong-secret", digest));
    }

    [Fact]
    public void Account_limits_define_basic_and_verified_daily_limits()
    {
        Assert.Equal(5_000m, AccountLimits.BasicDaily);
        Assert.Equal(30_000m, AccountLimits.VerifiedDaily);
    }

    [Fact]
    public void Movement_history_cursor_round_trips()
    {
        var occurredAtUtc = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var movementId = Guid.NewGuid();
        var encoded = MovementHistoryCursorCodec.Encode(occurredAtUtc, movementId);

        Assert.True(MovementHistoryCursorCodec.TryDecode(encoded, out var cursor));
        Assert.NotNull(cursor);
        Assert.Equal(occurredAtUtc, cursor.Value.OccurredAtUtc);
        Assert.Equal(movementId, cursor.Value.MovementId);
    }
}
