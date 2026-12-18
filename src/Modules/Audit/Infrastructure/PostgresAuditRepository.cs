using System.Collections.Immutable;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using PayLink.Audit.Application;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Domain;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.Audit.Infrastructure;

internal sealed class PostgresAuditRepository(PostgresCommandFactory commands) : IAuditRepository
{
    public async Task InsertAsync(
        AuditEntry entry,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO audit.audit_logs (
                audit_id, category, actor_account_id, actor_role, action,
                target_type, target_id, payment_reference, occurred_at_utc, reason, correlation_id,
                financial_transaction_id, movement_id, initiating_actor_account_id, initiating_actor_role,
                sender_account_id, sender_account_type, receiver_account_id, receiver_account_type,
                amount, currency, purpose, before_snapshot, after_snapshot
            )
            VALUES (
                @audit_id, @category, @actor_account_id, @actor_role, @action,
                @target_type, @target_id, @payment_reference, @occurred_at_utc, @reason, @correlation_id,
                @financial_transaction_id, @movement_id, @initiating_actor_account_id, @initiating_actor_role,
                @sender_account_id, @sender_account_type, @receiver_account_id, @receiver_account_type,
                @amount, @currency, @purpose, @before_snapshot::jsonb, @after_snapshot::jsonb
            );
            """, transaction);
        var financial = entry.Financial;
        var administrative = entry.Administrative;

        command.Parameters.AddWithValue("audit_id", entry.AuditId.Value);
        command.Parameters.AddWithValue("category", entry.Category.ToString());
        command.Parameters.AddWithValue("actor_account_id", (object?)entry.Actor.AccountId ?? DBNull.Value);
        command.Parameters.AddWithValue("actor_role", entry.Actor.Role.ToString());
        command.Parameters.AddWithValue("action", entry.Action);
        command.Parameters.AddWithValue("target_type", (object?)entry.Target?.Type ?? DBNull.Value);
        command.Parameters.AddWithValue("target_id", (object?)entry.Target?.Id ?? DBNull.Value);
        command.Parameters.AddWithValue("payment_reference", (object?)entry.PaymentReference ?? DBNull.Value);
        command.Parameters.AddWithValue("occurred_at_utc", entry.OccurredAtUtc.UtcDateTime);
        command.Parameters.AddWithValue("reason", (object?)entry.Reason ?? DBNull.Value);
        command.Parameters.AddWithValue("correlation_id", (object?)entry.CorrelationId ?? DBNull.Value);
        command.Parameters.AddWithValue("financial_transaction_id",
            (object?)financial?.FinancialTransactionId ?? DBNull.Value);
        command.Parameters.AddWithValue("movement_id", (object?)financial?.MovementId ?? DBNull.Value);
        command.Parameters.AddWithValue("initiating_actor_account_id",
            (object?)financial?.InitiatingActor.AccountId ?? DBNull.Value);
        command.Parameters.AddWithValue("initiating_actor_role",
            (object?)financial?.InitiatingActor.Role.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("sender_account_id", (object?)financial?.Sender.AccountId ?? DBNull.Value);
        command.Parameters.AddWithValue("sender_account_type",
            (object?)financial?.Sender.Type.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("receiver_account_id", (object?)financial?.Receiver.AccountId ?? DBNull.Value);
        command.Parameters.AddWithValue("receiver_account_type",
            (object?)financial?.Receiver.Type.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("amount", (object?)financial?.Amount.Amount ?? DBNull.Value);
        command.Parameters.AddWithValue("currency", (object?)financial?.Amount.Currency ?? DBNull.Value);
        command.Parameters.AddWithValue("purpose", (object?)financial?.Purpose ?? DBNull.Value);
        command.Parameters.AddWithValue("before_snapshot",
            administrative?.Before is null
                ? DBNull.Value
                : JsonSerializer.Serialize(administrative.Before));
        command.Parameters.AddWithValue("after_snapshot",
            administrative?.After is null
                ? DBNull.Value
                : JsonSerializer.Serialize(administrative.After));

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<Page<AuditView>> QueryHistoryAsync(
        AuditTarget? target,
        string? paymentReference,
        PageRequest page,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var hasTarget = target is not null
            && !string.IsNullOrWhiteSpace(target.Type)
            && !string.IsNullOrWhiteSpace(target.Id);
        var cursor = AuditHistoryCursorCodec.TryDecode(page.Cursor, out var decodedCursor)
            ? decodedCursor
            : throw new ArgumentException("The audit history cursor is invalid.", nameof(page));
        await using var command = commands.CreateCommand("""
            SELECT audit_id, category, actor_account_id, actor_role, action,
                target_type, target_id, payment_reference, occurred_at_utc, reason, correlation_id,
                financial_transaction_id, movement_id, initiating_actor_account_id, initiating_actor_role,
                sender_account_id, sender_account_type, receiver_account_id, receiver_account_type,
                amount, currency, purpose, before_snapshot, after_snapshot
            FROM audit.audit_logs
            WHERE (@target_type IS NULL OR (target_type = @target_type AND target_id = @target_id))
                AND (@payment_reference IS NULL OR payment_reference = @payment_reference)
                AND (@cursor_time IS NULL OR (occurred_at_utc, audit_id)
                    < (@cursor_time::timestamptz, @cursor_audit_id::uuid))
            ORDER BY occurred_at_utc DESC, audit_id DESC
            LIMIT @limit;
            """, transaction);
        command.Parameters.AddWithValue("target_type", NpgsqlDbType.Text,
            hasTarget ? target!.Type : DBNull.Value);
        command.Parameters.AddWithValue("target_id", NpgsqlDbType.Text,
            hasTarget ? target!.Id : DBNull.Value);
        command.Parameters.AddWithValue("payment_reference", NpgsqlDbType.Text,
            string.IsNullOrWhiteSpace(paymentReference) ? DBNull.Value : paymentReference);
        command.Parameters.AddWithValue("cursor_time", NpgsqlDbType.TimestampTz,
            cursor is null ? DBNull.Value : cursor.Value.OccurredAtUtc.UtcDateTime);
        command.Parameters.AddWithValue("cursor_audit_id", NpgsqlDbType.Uuid,
            cursor is null ? DBNull.Value : cursor.Value.AuditId);
        command.Parameters.AddWithValue("limit", NpgsqlDbType.Integer, page.Limit + 1);
        var entries = new List<AuditEntry>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                entries.Add(ReadEntry(reader));
            }
        }

        var hasMore = entries.Count > page.Limit;
        if (hasMore)
        {
            entries.RemoveAt(entries.Count - 1);
        }

        var nextCursor = hasMore
            ? AuditHistoryCursorCodec.Encode(entries[^1].OccurredAtUtc, entries[^1].AuditId.Value)
            : null;
        return new Page<AuditView>(
            entries.Select(entry => entry.ToView()).ToImmutableArray(),
            page,
            nextCursor);
    }

    private static AuditEntry ReadEntry(NpgsqlDataReader reader)
    {
        var category = Enum.Parse<AuditCategory>(reader.GetString(1));
        var target = reader.IsDBNull(5) || reader.IsDBNull(6)
            ? null
            : new AuditTarget(reader.GetString(5), reader.GetString(6));
        var financial = reader.IsDBNull(11)
            ? null
            : new FinancialAuditView(
                reader.GetGuid(11),
                reader.GetGuid(12),
                ReadActor(reader, 13, 14),
                new FinancialAccountReference(
                    reader.GetGuid(15),
                    Enum.Parse<FinancialAccountType>(reader.GetString(16))),
                new FinancialAccountReference(
                    reader.GetGuid(17),
                    Enum.Parse<FinancialAccountType>(reader.GetString(18))),
                new Money(reader.GetDecimal(19), reader.GetString(20)),
                reader.GetString(21));
        var administrative = category == AuditCategory.Administrative
            ? new AdministrativeAuditView(ReadSnapshot(reader, 22), ReadSnapshot(reader, 23))
            : null;

        return new AuditEntry(
            new AuditId(reader.GetGuid(0)),
            category,
            ReadActor(reader, 2, 3),
            reader.GetString(4),
            target,
            reader.IsDBNull(7) ? null : reader.GetString(7),
            new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Utc)),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            financial,
            administrative);
    }

    private static ActorIdentity ReadActor(NpgsqlDataReader reader, int accountIdIndex, int roleIndex) =>
        new(reader.IsDBNull(accountIdIndex) ? null : reader.GetGuid(accountIdIndex),
            Enum.Parse<ActorRole>(reader.GetString(roleIndex)));

    private static AuditPropertySnapshot? ReadSnapshot(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index)
            ? null
            : JsonSerializer.Deserialize<AuditPropertySnapshot>(reader.GetString(index))
                ?? throw new JsonException("The stored audit property snapshot is empty.");

}
