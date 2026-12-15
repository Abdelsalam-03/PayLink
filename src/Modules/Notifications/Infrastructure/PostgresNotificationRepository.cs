using Npgsql;
using NpgsqlTypes;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Notifications.Application;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Notifications.Domain;

namespace PayLink.Notifications.Infrastructure;

internal sealed class PostgresNotificationRepository(PostgresCommandFactory commands) : INotificationRepository
{
    public async Task<NotificationDeliveryRecord?> TryCreateDeliveryAsync(
        NotificationDeliveryRecord delivery,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            INSERT INTO notifications.deliveries
                (delivery_id, reference_kind, reference_value, source_event_id, channel, recipient_account_id,
                 destination_ref, template_key, template_data, state, attempt_count, max_attempts,
                 safe_failure_reason, created_at, last_attempt_at)
            VALUES
                (@id, @ref_kind, @ref_val, @event_id, @channel, @account_id,
                 @dest, @tpl_key, @tpl_data, @state, @attempts, @max_attempts,
                 @reason, @created_at, @last_attempt)
            ON CONFLICT (reference_kind, reference_value, channel, destination_ref) DO NOTHING
            RETURNING delivery_id, reference_kind, reference_value, source_event_id, channel, recipient_account_id,
                      destination_ref, template_key, template_data::text, state, attempt_count, max_attempts,
                      safe_failure_reason, created_at, last_attempt_at;
            """, transaction);

        cmd.Parameters.AddWithValue("id", delivery.DeliveryId);
        cmd.Parameters.AddWithValue("ref_kind", (short)delivery.Reference.Kind);
        cmd.Parameters.AddWithValue("ref_val", delivery.Reference.Value);
        cmd.Parameters.AddWithValue("event_id", NpgsqlDbType.Uuid, (object?)delivery.SourceEventId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("channel", (short)delivery.Channel);
        cmd.Parameters.AddWithValue("account_id", NpgsqlDbType.Uuid, (object?)delivery.RecipientAccountId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("dest", delivery.DestinationReference);
        cmd.Parameters.AddWithValue("tpl_key", delivery.TemplateKey);
        cmd.Parameters.AddWithValue("tpl_data", NpgsqlDbType.Jsonb, delivery.TemplateDataJson);
        cmd.Parameters.AddWithValue("state", (short)delivery.State);
        cmd.Parameters.AddWithValue("attempts", delivery.AttemptCount);
        cmd.Parameters.AddWithValue("max_attempts", delivery.MaxAttempts);
        cmd.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)delivery.SafeFailureReason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("created_at", delivery.CreatedAtUtc.ToUniversalTime());
        cmd.Parameters.AddWithValue("last_attempt", NpgsqlDbType.TimestampTz, (object?)delivery.LastAttemptAtUtc?.ToUniversalTime() ?? DBNull.Value);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadDelivery(reader) : null;
    }

    public async Task<NotificationDeliveryRecord?> GetByIdAsync(
        Guid deliveryId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            SELECT delivery_id, reference_kind, reference_value, source_event_id, channel, recipient_account_id,
                   destination_ref, template_key, template_data::text, state, attempt_count, max_attempts,
                   safe_failure_reason, created_at, last_attempt_at
            FROM notifications.deliveries
            WHERE delivery_id = @id;
            """, transaction);
        cmd.Parameters.AddWithValue("id", deliveryId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadDelivery(reader) : null;
    }

    public async Task UpdateDeliveryAndLogAttemptAsync(
        NotificationDeliveryRecord updated,
        bool succeeded,
        string? providerReference,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var update = commands.CreateCommand("""
            UPDATE notifications.deliveries
            SET state = @state,
                attempt_count = @attempts,
                safe_failure_reason = @reason,
                last_attempt_at = @last_attempt
            WHERE delivery_id = @id;
            """, transaction);
        update.Parameters.AddWithValue("id", updated.DeliveryId);
        update.Parameters.AddWithValue("state", (short)updated.State);
        update.Parameters.AddWithValue("attempts", updated.AttemptCount);
        update.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)updated.SafeFailureReason ?? DBNull.Value);
        update.Parameters.AddWithValue("last_attempt", NpgsqlDbType.TimestampTz,
            (object?)updated.LastAttemptAtUtc?.ToUniversalTime() ?? DBNull.Value);
        await update.ExecuteNonQueryAsync(cancellationToken);

        await using var attempt = commands.CreateCommand("""
            INSERT INTO notifications.delivery_attempts
                (attempt_id, delivery_id, attempt_number, succeeded, safe_failure_reason, provider_reference, attempted_at)
            VALUES
                (@attempt_id, @delivery_id, @attempt_number, @succeeded, @reason, @provider_ref, @attempted_at)
            ON CONFLICT (delivery_id, attempt_number) DO NOTHING;
            """, transaction);
        attempt.Parameters.AddWithValue("attempt_id", Guid.NewGuid());
        attempt.Parameters.AddWithValue("delivery_id", updated.DeliveryId);
        attempt.Parameters.AddWithValue("attempt_number", updated.AttemptCount);
        attempt.Parameters.AddWithValue("succeeded", succeeded);
        attempt.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)updated.SafeFailureReason ?? DBNull.Value);
        attempt.Parameters.AddWithValue("provider_ref", NpgsqlDbType.Text, (object?)providerReference ?? DBNull.Value);
        attempt.Parameters.AddWithValue("attempted_at",
            (updated.LastAttemptAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime());
        await attempt.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<NotificationDeliveryRecord>> ListByReferenceAsync(
        DeliveryReference reference,
        Guid? afterDeliveryId,
        int limit,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var cmd = commands.CreateCommand("""
            SELECT delivery_id, reference_kind, reference_value, source_event_id, channel, recipient_account_id,
                   destination_ref, template_key, template_data::text, state, attempt_count, max_attempts,
                   safe_failure_reason, created_at, last_attempt_at
            FROM notifications.deliveries
            WHERE reference_kind = @kind
              AND reference_value = @value
              AND (@after IS NULL OR delivery_id > @after)
            ORDER BY delivery_id ASC
            LIMIT @limit;
            """, transaction);
        cmd.Parameters.AddWithValue("kind", (short)reference.Kind);
        cmd.Parameters.AddWithValue("value", reference.Value);
        cmd.Parameters.AddWithValue("after", NpgsqlDbType.Uuid, (object?)afterDeliveryId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("limit", limit);

        var list = new List<NotificationDeliveryRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadDelivery(reader));
        }
        return list;
    }

    private static NotificationDeliveryRecord ReadDelivery(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0),
            new DeliveryReference((DeliveryReferenceKind)reader.GetInt16(1), reader.GetString(2)),
            reader.IsDBNull(3) ? null : reader.GetGuid(3),
            (NotificationChannel)reader.GetInt16(4),
            reader.IsDBNull(5) ? null : reader.GetGuid(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            (DeliveryState)reader.GetInt16(9),
            reader.GetInt32(10),
            reader.GetInt32(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.GetFieldValue<DateTimeOffset>(13),
            reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14));
}
