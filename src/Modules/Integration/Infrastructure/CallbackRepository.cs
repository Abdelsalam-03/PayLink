using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.Integration.Infrastructure;

internal sealed record CallbackClaim(Guid ClaimId, Guid ServiceId, decimal Principal, string CorrelationId,
    string DispatchState, string? ProviderReference);

internal sealed class CallbackRepository(PostgresCommandFactory commands)
{
    internal async Task<CallbackClaim?> FindClaimAsync(string paymentReference, Guid billerId,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        // Lock the claim while validating and inserting its callback observation. This also
        // serializes concurrent deliveries for the same original payment reference.
        await using var command = commands.CreateCommand("""
            SELECT c.claim_id, c.service_id, c.principal, c.correlation_id, c.dispatch_state
            FROM integration.execution_claims c
            WHERE c.payment_reference = @payment_reference AND c.biller_id = @biller_id
            FOR UPDATE OF c
            """, transaction);
        command.Parameters.AddWithValue("payment_reference", paymentReference);
        command.Parameters.AddWithValue("biller_id", billerId);
        Guid claimId;
        Guid serviceId;
        decimal principal;
        string correlationId;
        string dispatchState;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            claimId = reader.GetGuid(0);
            serviceId = reader.GetGuid(1);
            principal = reader.GetDecimal(2);
            correlationId = reader.GetString(3);
            dispatchState = reader.GetString(4);
        }

        // Read in a new statement after obtaining the lock, so a concurrent accepted
        // response committed while we waited is visible under READ COMMITTED.
        await using var reference = commands.CreateCommand("""
            SELECT observation->>'ExternalReference' FROM integration.outcome_evidence
            WHERE payment_reference = @payment_reference
              AND observation->>'ExternalReference' IS NOT NULL
            ORDER BY received_at_utc, evidence_id LIMIT 1
            """, transaction);
        reference.Parameters.AddWithValue("payment_reference", paymentReference);
        var bound = await reference.ExecuteScalarAsync(cancellationToken) as string;
        return new CallbackClaim(claimId, serviceId, principal, correlationId, dispatchState, bound);
    }

    internal async Task<bool> InsertReceiptAsync(Guid billerId, string eventId, string bodyHash,
        Guid evidenceId, string paymentReference, DateTimeOffset receivedAt,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO integration.callback_receipts
                (biller_id, event_id, body_sha256, evidence_id, payment_reference, received_at_utc)
            VALUES (@biller_id, @event_id, @body_hash, @evidence_id, @payment_reference, @received_at)
            ON CONFLICT (biller_id, event_id) DO NOTHING
            """, transaction);
        command.Parameters.AddWithValue("biller_id", billerId);
        command.Parameters.AddWithValue("event_id", eventId);
        command.Parameters.AddWithValue("body_hash", bodyHash);
        command.Parameters.AddWithValue("evidence_id", evidenceId);
        command.Parameters.AddWithValue("payment_reference", paymentReference);
        command.Parameters.AddWithValue("received_at", receivedAt);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    internal async Task<(string Hash, string Reference)?> ExistingReceiptAsync(Guid billerId, string eventId,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT body_sha256, payment_reference FROM integration.callback_receipts
            WHERE biller_id = @biller_id AND event_id = @event_id
            """, transaction);
        command.Parameters.AddWithValue("biller_id", billerId);
        command.Parameters.AddWithValue("event_id", eventId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? (reader.GetString(0), reader.GetString(1)) : null;
    }
}
