using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Domain;

namespace PayLink.Payments.Infrastructure;

internal sealed record RequestKey(Guid Initiator, string Fingerprint, string Reference);

internal sealed class PaymentRepository(PostgresCommandFactory commands)
{
    /// <summary>Claims the key. A concurrent claim waits here until the first transaction ends.</summary>
    public async Task<bool> TryClaimKeyAsync(string key, RequestKey value, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command(
            "INSERT INTO payments.payment_request_key VALUES (@p0, @p1, @p2, @p3) ON CONFLICT DO NOTHING",
            tx, key, value.Initiator, value.Fingerprint, value.Reference);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<RequestKey?> GetKeyAsync(string key, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command(
            "SELECT initiator, fingerprint, reference FROM payments.payment_request_key WHERE idempotency_key = @p0",
            tx, key);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new RequestKey(reader.GetGuid(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    public async Task SaveAsync(PaymentRecord p, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command("""
            INSERT INTO payments.payment VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @data)
            ON CONFLICT (reference) DO UPDATE
            SET status = EXCLUDED.status, sent_at = EXCLUDED.sent_at, data = EXCLUDED.data
            """, tx, p.Reference, p.PayerAccountId, p.Service.BillerId, p.Service.ServiceId, (int)p.Status,
            p.CreatedAtUtc.ToUniversalTime(), (object?)p.SentAtUtc?.ToUniversalTime() ?? DBNull.Value);
        command.Parameters.AddWithValue("data", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(p));
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task AddEventAsync(
        PaymentRecord p, string type, ActorIdentity actor, DateTimeOffset at, string detail,
        ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command("""
            INSERT INTO payments.payment_event
                (reference, version, status, type, occurred_at, actor_account_id, actor_role, detail)
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7)
            """, tx, p.Reference, p.Version, (int)p.Status, type, at.ToUniversalTime(),
            (object?)actor.AccountId ?? DBNull.Value, (int)actor.Role, detail);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<PaymentRecord?> GetAsync(
        string reference, ITransactionContext tx, CancellationToken ct, bool forUpdate = false)
    {
        var sql = "SELECT data FROM payments.payment WHERE reference = @p0" + (forUpdate ? " FOR UPDATE" : "");
        await using var command = Command(sql, tx, reference);
        return (await ReadAsync(command, ct)).SingleOrDefault();
    }

    public async Task<List<PaymentRecord>> ListAsync(
        PaymentListFilterValues filter, DateTimeOffset? afterCreated, string? afterReference, int take,
        ITransactionContext tx, CancellationToken ct)
    {
        var conditions = new List<string> { "TRUE" };
        var values = new List<object>();
        void Add(string condition, object value)
        {
            conditions.Add(condition.Replace("?", $"@p{values.Count}"));
            values.Add(value);
        }

        if (filter.Payer is { } payer) Add("payer_account_id = ?", payer);
        if (filter.Status is { } status) Add("status = ?", (int)status);
        if (filter.Service is { } service)
        {
            Add("biller_id = ?", service.BillerId);
            Add("service_id = ?", service.ServiceId);
        }

        if (filter.From is { } from) Add("created_at >= ?", from.ToUniversalTime());
        if (filter.Before is { } before) Add("created_at < ?", before.ToUniversalTime());
        if (afterCreated is { } created)
        {
            conditions.Add($"(created_at, reference) < (@p{values.Count}, @p{values.Count + 1})");
            values.Add(created.ToUniversalTime());
            values.Add(afterReference!);
        }

        await using var command = Command(
            $"SELECT data FROM payments.payment WHERE {string.Join(" AND ", conditions)} " +
            $"ORDER BY created_at DESC, reference DESC LIMIT {take}", tx, [.. values]);
        return await ReadAsync(command, ct);
    }

    /// <summary>Returns payments as they stood at the cutoff, ordered by reference.</summary>
    public async Task<List<SettlementPaymentView>> ListSettlementAsync(
        Guid billerId, DateTimeOffset dayStart, DateTimeOffset dayEnd, DateTimeOffset cutoff, string after, int take,
        ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command($"""
            SELECT p.data, e.status, e.version, e.occurred_at
            FROM payments.payment p
            JOIN LATERAL (
                SELECT status, version, occurred_at FROM payments.payment_event
                WHERE reference = p.reference AND occurred_at <= @p3 ORDER BY id DESC LIMIT 1
            ) e ON TRUE
            WHERE p.biller_id = @p0 AND p.sent_at >= @p1 AND p.sent_at < @p2 AND p.sent_at <= @p3
                AND p.reference > @p4
            ORDER BY p.reference LIMIT {take}
            """, tx, billerId, dayStart.ToUniversalTime(), dayEnd.ToUniversalTime(), cutoff.ToUniversalTime(), after);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<SettlementPaymentView>();
        while (await reader.ReadAsync(ct))
        {
            var p = JsonSerializer.Deserialize<PaymentRecord>(reader.GetString(0))!;
            var status = (PaymentStatus)reader.GetInt32(1);
            rows.Add(new SettlementPaymentView(p.Reference, p.Service, p.Principal, status, p.CreatedAtUtc,
                p.SentAtUtc, PaymentState.For(status).IsFinal ? reader.GetFieldValue<DateTimeOffset>(3) : null,
                reader.GetInt64(2)));
        }

        return rows;
    }

    public async Task<List<PaymentHistoryItem>> GetEventsAsync(string reference, ITransactionContext tx, CancellationToken ct)
    {
        await using var command = Command("""
            SELECT type, occurred_at, actor_account_id, actor_role, detail
            FROM payments.payment_event WHERE reference = @p0 ORDER BY id
            """, tx, reference);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<PaymentHistoryItem>();
        while (await reader.ReadAsync(ct))
        {
            items.Add(new PaymentHistoryItem(PaymentHistorySource.Payments, reader.GetString(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                new ActorIdentity(reader.IsDBNull(2) ? null : reader.GetGuid(2), (ActorRole)reader.GetInt32(3)),
                reader.GetString(4), reference));
        }

        return items;
    }

    private static async Task<List<PaymentRecord>> ReadAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<PaymentRecord>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(JsonSerializer.Deserialize<PaymentRecord>(reader.GetString(0))!);
        }

        return rows;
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

internal sealed record PaymentListFilterValues(
    Guid? Payer, PaymentStatus? Status, ServiceKey? Service, DateTimeOffset? From, DateTimeOffset? Before);
