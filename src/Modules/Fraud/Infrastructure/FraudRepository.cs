using Npgsql;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.Fraud.Contracts.DTOs;

namespace PayLink.Fraud.Infrastructure;

internal sealed record Reservation(
    Guid Id,
    string PaymentReference,
    Guid PayerAccountId,
    DateOnly CairoDay,
    decimal Total,
    decimal DailyLimit,
    LimitReservationStatus Status,
    long RuleVersion);

internal enum BlockKind
{
    Support,
    Automatic
}

internal sealed class FraudRepository(PostgresCommandFactory commands)
{
    /// <summary>Serializes all admission decisions for one payer until the transaction ends.</summary>
    public async Task LockPayerAsync(Guid payer, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command("SELECT pg_advisory_xact_lock(hashtextextended(@p0, 0))", tx, $"fraud:{payer:N}");
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<LimitPolicySnapshot?> GetPolicyAsync(VerificationLevel level, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command(
            "SELECT minimum_principal, maximum_principal, daily_total, version FROM fraud.limit_policy WHERE level = @p0",
            tx, (int)level);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new LimitPolicySnapshot(level, new Money(reader.GetDecimal(0)), new Money(reader.GetDecimal(1)),
                new Money(reader.GetDecimal(2)), reader.GetInt64(3))
            : null;
    }

    public async Task<bool> UpdatePolicyAsync(
        LimitPolicySnapshot policy, long expectedVersion, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command("""
            UPDATE fraud.limit_policy
            SET minimum_principal = @p0, maximum_principal = @p1, daily_total = @p2, version = @p3
            WHERE level = @p4 AND version = @p5
            """, tx, policy.MinimumPrincipal.Amount, policy.MaximumPrincipal.Amount, policy.DailyTotalLimit.Amount,
            policy.Version, (int)policy.Level, expectedVersion);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<decimal> GetUsageAsync(Guid payer, DateOnly day, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command("""
            SELECT COALESCE(SUM(total), 0) FROM fraud.limit_reservation
            WHERE payer_account_id = @p0 AND cairo_day = @p1 AND status <> @p2
            """, tx, payer, day, (int)LimitReservationStatus.Released);
        return (decimal)(await command.ExecuteScalarAsync(ct))!;
    }

    public async Task<int> CountAttemptsAsync(Guid payer, DateTimeOffset since, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command(
            "SELECT COUNT(*) FROM fraud.velocity_attempt WHERE payer_account_id = @p0 AND at_utc > @p1",
            tx, payer, since.ToUniversalTime());
        return checked((int)(long)(await command.ExecuteScalarAsync(ct))!);
    }

    public async Task<bool> AddAttemptAsync(
        string key, Guid payer, DateTimeOffset at, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command(
            "INSERT INTO fraud.velocity_attempt VALUES (@p0, @p1, @p2) ON CONFLICT DO NOTHING",
            tx, key, payer, at.ToUniversalTime());
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<BlockSnapshot> GetBlocksAsync(Guid account, DateTimeOffset at, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command("""
            SELECT kind, started_at, expires_at, reason FROM fraud.account_block
            WHERE account_id = @p0 AND (expires_at IS NULL OR expires_at > @p1)
            """, tx, account, at.ToUniversalTime());
        await using var reader = await command.ExecuteReaderAsync(ct);
        AccountBlockView? support = null, automatic = null;
        while (await reader.ReadAsync(ct))
        {
            var view = new AccountBlockView(
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetString(3));
            if (reader.GetInt32(0) == (int)BlockKind.Support)
            {
                support = view;
            }
            else
            {
                automatic = view;
            }
        }

        return new BlockSnapshot(account, support, automatic);
    }

    public async Task SetBlockAsync(
        Guid account, BlockKind kind, DateTimeOffset started, DateTimeOffset? expires, string reason,
        ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command("""
            INSERT INTO fraud.account_block VALUES (@p0, @p1, @p2, @p3, @p4)
            ON CONFLICT (account_id, kind) DO UPDATE
            SET started_at = EXCLUDED.started_at, expires_at = EXCLUDED.expires_at, reason = EXCLUDED.reason
            """, tx, account, (int)kind, started.ToUniversalTime(),
            (object?)expires?.ToUniversalTime() ?? DBNull.Value, reason);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task RemoveBlockAsync(Guid account, BlockKind kind, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command(
            "DELETE FROM fraud.account_block WHERE account_id = @p0 AND kind = @p1", tx, account, (int)kind);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task InsertReservationAsync(Reservation r, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command(
            "INSERT INTO fraud.limit_reservation VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7)",
            tx, r.Id, r.PaymentReference, r.PayerAccountId, r.CairoDay, r.Total, r.DailyLimit, (int)r.Status, r.RuleVersion);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<Reservation?> GetReservationAsync(Guid id, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command("SELECT * FROM fraud.limit_reservation WHERE id = @p0 FOR UPDATE", tx, id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new Reservation(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                reader.GetFieldValue<DateOnly>(3), reader.GetDecimal(4), reader.GetDecimal(5),
                (LimitReservationStatus)reader.GetInt32(6), reader.GetInt64(7))
            : null;
    }

    public async Task SetReservationStatusAsync(
        Guid id, LimitReservationStatus status, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command(
            "UPDATE fraud.limit_reservation SET status = @p1 WHERE id = @p0", tx, id, (int)status);
        await command.ExecuteNonQueryAsync(ct);
    }

    private NpgsqlCommand Command(string sql, ITransactionContext tx, params object[] values)
    {
        var command = commands.CreateCommand(sql, tx);
        for (var index = 0; index < values.Length; index++)
        {
            command.Parameters.AddWithValue($"p{index}", values[index]);
        }

        return command;
    }
}
