using Npgsql;
using NpgsqlTypes;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.BuildingBlocks.Infrastructure.Persistence;

internal enum QueueKind
{
    Outbox,
    Jobs
}

internal sealed record ClaimedWork(
    string Key, string ContractName, int Version, string Message, Guid LeaseToken);

internal sealed class DurableQueue(
    PostgresDatabase database,
    PostgresCommandFactory commands,
    IClock clock,
    PayLinkInfrastructureOptions options)
{
    internal async Task<bool> EnqueueAsync(
        QueueKind kind,
        string key,
        string contractName,
        int version,
        string message,
        DateTimeOffset dueAtUtc,
        int maxAttempts,
        TimeSpan retryDelay,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand($"""
            INSERT INTO {Table(kind)}
                (item_key, contract_name, schema_version, message, available_at, max_attempts, retry_delay)
            VALUES (@key, @type, @version, @message, @due, @max, @delay)
            ON CONFLICT (item_key) DO NOTHING;
            """, transaction);
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("type", contractName);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("message", NpgsqlDbType.Jsonb, message);
        command.Parameters.AddWithValue("due", dueAtUtc.ToUniversalTime());
        command.Parameters.AddWithValue("max", maxAttempts);
        command.Parameters.AddWithValue("delay", retryDelay);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    internal async Task<ClaimedWork?> TryClaimAsync(QueueKind kind, CancellationToken cancellationToken)
    {
        var table = Table(kind);
        await using var command = database.GetDataSource().CreateCommand($"""
            WITH due AS (
                SELECT item_key FROM {table}
                WHERE status = 0 AND available_at <= @now
                    AND (lease_until IS NULL OR lease_until <= @now)
                ORDER BY available_at, item_key
                LIMIT 1 FOR UPDATE SKIP LOCKED
            )
            UPDATE {table} AS work
            SET attempts = LEAST(work.attempts + 1, work.max_attempts),
                status = CASE WHEN work.attempts = work.max_attempts THEN 3 ELSE 0 END,
                lease_token = CASE WHEN work.attempts = work.max_attempts THEN NULL ELSE @lease END,
                lease_until = CASE WHEN work.attempts = work.max_attempts THEN NULL ELSE @expiry END,
                last_failure = CASE WHEN work.attempts = work.max_attempts THEN 'lease_expired'
                    ELSE work.last_failure END
            FROM due
            WHERE work.item_key = due.item_key
            RETURNING work.item_key, work.contract_name, work.schema_version,
                work.message, work.lease_token;
            """);
        var now = clock.UtcNow.ToUniversalTime();
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("lease", Guid.NewGuid());
        command.Parameters.AddWithValue("expiry", now + options.LeaseDuration);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) && !reader.IsDBNull(4)
            ? new ClaimedWork(reader.GetString(0), reader.GetString(1), reader.GetInt32(2),
                reader.GetString(3), reader.GetGuid(4))
            : null;
    }

    internal async Task<bool> HoldOutboxLeaseAsync(
        ClaimedWork claim,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT 1 FROM paylink_technical.outbox
            WHERE item_key = @key AND status = 0 AND lease_token = @lease AND lease_until > @now
            FOR UPDATE;
            """, transaction);
        AddClaimParameters(command, claim);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    internal async Task CompleteAsync(QueueKind kind, ClaimedWork claim, CancellationToken cancellationToken)
    {
        await using var command = database.GetDataSource().CreateCommand($"""
            UPDATE {Table(kind)}
            SET status = 1, lease_token = NULL, lease_until = NULL, last_failure = NULL
            WHERE item_key = @key AND status = 0 AND lease_token = @lease AND lease_until > @now;
            """);
        AddClaimParameters(command, claim);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal async Task FailAsync(
        QueueKind kind,
        ClaimedWork claim,
        string failure,
        CancellationToken cancellationToken)
    {
        await using var command = database.GetDataSource().CreateCommand($"""
            UPDATE {Table(kind)}
            SET status = CASE WHEN attempts = max_attempts THEN 3 ELSE 0 END,
                available_at = @now + retry_delay,
                lease_token = NULL,
                lease_until = NULL,
                last_failure = @failure
            WHERE item_key = @key AND status = 0 AND lease_token = @lease AND lease_until > @now;
            """);
        AddClaimParameters(command, claim);
        command.Parameters.AddWithValue("failure", failure);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal async Task<bool> CancelJobAsync(
        string jobKey, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            UPDATE paylink_technical.jobs
            SET status = 2, lease_token = NULL, lease_until = NULL
            WHERE item_key = @key AND status = 0 AND (lease_until IS NULL OR lease_until <= @now);
            """, transaction);
        command.Parameters.AddWithValue("key", jobKey);
        command.Parameters.AddWithValue("now", clock.UtcNow.ToUniversalTime());
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private void AddClaimParameters(NpgsqlCommand command, ClaimedWork claim)
    {
        command.Parameters.AddWithValue("key", claim.Key);
        command.Parameters.AddWithValue("lease", claim.LeaseToken);
        command.Parameters.AddWithValue("now", clock.UtcNow.ToUniversalTime());
    }

    private static string Table(QueueKind kind) => kind switch
    {
        QueueKind.Outbox => "paylink_technical.outbox",
        QueueKind.Jobs => "paylink_technical.jobs",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
