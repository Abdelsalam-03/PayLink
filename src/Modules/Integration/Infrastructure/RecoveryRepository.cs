using System.Text.Json;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.Integration.Infrastructure;

internal sealed record RecoveryClaim(Guid ClaimId, ServiceKey Service, Money Principal,
    ActorContext Actor, string DispatchState);

internal sealed class RecoveryRepository(PostgresCommandFactory commands)
{
    internal async Task<RecoveryClaim?> LockClaimAsync(string paymentReference, ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT claim_id, biller_id, service_id, principal, actor::text, dispatch_state
            FROM integration.execution_claims WHERE payment_reference = @reference FOR UPDATE
            """, transaction);
        command.Parameters.AddWithValue("reference", paymentReference);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new RecoveryClaim(reader.GetGuid(0), new ServiceKey(reader.GetGuid(1), reader.GetGuid(2)),
            new Money(reader.GetDecimal(3)),
            JsonSerializer.Deserialize<ActorContext>(reader.GetString(4))
                ?? throw new InvalidOperationException("Execution actor is missing."), reader.GetString(5));
    }

    internal Task<bool> HasFinalAsync(string paymentReference, ITransactionContext transaction,
        CancellationToken cancellationToken) => HasOutcomeAsync(paymentReference, "final", transaction, cancellationToken);

    internal Task<bool> HasUnknownAsync(string paymentReference, ITransactionContext transaction,
        CancellationToken cancellationToken) => HasOutcomeAsync(paymentReference, "unknown", transaction, cancellationToken);

    internal Task<bool> HasAcceptedAsync(string paymentReference, ITransactionContext transaction,
        CancellationToken cancellationToken) => HasOutcomeAsync(paymentReference, "accepted", transaction, cancellationToken);

    private async Task<bool> HasOutcomeAsync(string reference, string kind, ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var predicate = kind switch
        {
            "final" => "observation->>'IsAuthoritative' = 'true' AND observation->>'Outcome' IN ('0', '1')",
            "unknown" => "observation->>'Outcome' = '3'",
            "accepted" => "observation->>'Outcome' = '2'",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        await using var command = commands.CreateCommand($"""
            SELECT EXISTS (SELECT 1 FROM integration.outcome_evidence
                WHERE payment_reference = @reference AND {predicate})
            """, transaction);
        command.Parameters.AddWithValue("reference", reference);
        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    internal async Task<DateTimeOffset?> ExistingEpisodeAsync(string reference, ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT unknown_since_utc FROM integration.recovery_episodes
            WHERE payment_reference = @reference ORDER BY unknown_since_utc LIMIT 1
            """, transaction);
        command.Parameters.AddWithValue("reference", reference);
        return await command.ExecuteScalarAsync(cancellationToken) is DateTime value
            ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)) : null;
    }

    internal async Task<bool> InsertEpisodeAsync(string reference, DateTimeOffset unknownSince,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO integration.recovery_episodes (payment_reference, unknown_since_utc)
            VALUES (@reference, @unknown_since) ON CONFLICT DO NOTHING
            """, transaction);
        command.Parameters.AddWithValue("reference", reference);
        command.Parameters.AddWithValue("unknown_since", unknownSince.ToUniversalTime());
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    internal async Task<bool> ActiveEpisodeAsync(string reference, DateTimeOffset unknownSince,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT active FROM integration.recovery_episodes
            WHERE payment_reference = @reference AND unknown_since_utc = @unknown_since
            """, transaction);
        command.Parameters.AddWithValue("reference", reference);
        command.Parameters.AddWithValue("unknown_since", unknownSince.ToUniversalTime());
        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    internal async Task<bool> InsertStatusAttemptAsync(string reference, DateTimeOffset unknownSince,
        int slot, Guid evidenceId, DateTimeOffset startedAt, ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO integration.status_attempts
                (payment_reference, unknown_since_utc, slot, evidence_id, started_at_utc)
            VALUES (@reference, @unknown_since, @slot, @evidence_id, @started_at)
            ON CONFLICT (payment_reference, unknown_since_utc, slot) DO NOTHING
            """, transaction);
        command.Parameters.AddWithValue("reference", reference);
        command.Parameters.AddWithValue("unknown_since", unknownSince.ToUniversalTime());
        command.Parameters.AddWithValue("slot", (short)slot);
        command.Parameters.AddWithValue("evidence_id", evidenceId);
        command.Parameters.AddWithValue("started_at", startedAt);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    internal async Task<bool> MarkStatusObservedAsync(string reference, DateTimeOffset unknownSince,
        int slot, Guid evidenceId, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            UPDATE integration.status_attempts SET observed = true
            WHERE payment_reference = @reference AND unknown_since_utc = @unknown_since
                AND slot = @slot AND evidence_id = @evidence_id AND observed = false
            """, transaction);
        command.Parameters.AddWithValue("reference", reference);
        command.Parameters.AddWithValue("unknown_since", unknownSince.ToUniversalTime());
        command.Parameters.AddWithValue("slot", (short)slot);
        command.Parameters.AddWithValue("evidence_id", evidenceId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    internal async Task<bool> InsertDeadlineObservationAsync(string reference, Guid evidenceId,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO integration.confirmation_deadline_observations (payment_reference, evidence_id)
            VALUES (@reference, @evidence_id) ON CONFLICT (payment_reference) DO NOTHING
            """, transaction);
        command.Parameters.AddWithValue("reference", reference);
        command.Parameters.AddWithValue("evidence_id", evidenceId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }
}
