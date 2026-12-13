using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;

namespace PayLink.Integration.Infrastructure;

internal sealed record StoredExecutionClaim(Guid ClaimId, string Fingerprint, string DispatchState);
internal sealed record StoredHistoryRow(OutcomeEvidence Evidence, DateTimeOffset StoredAtUtc);

internal sealed class ExecutionRepository(PostgresCommandFactory commands)
{
    internal static string Fingerprint(ExecutionRequest request)
    {
        var canonical = JsonSerializer.Serialize(new
        {
            request.PaymentReference,
            request.Service.BillerId,
            request.Service.ServiceId,
            request.BillReference,
            request.Inputs.SchemaVersion,
            Fields = request.Inputs.Fields.OrderBy(field => field.Key, StringComparer.Ordinal)
                .Select(field => new { field.Key, field.Value.Kind, field.Value.Value }).ToArray(),
            request.Principal.Amount,
            request.Principal.Currency,
            request.Actor,
            request.IntentId
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    internal async Task<bool> TryClaimAsync(ExecutionRequest request, Guid claimId, string fingerprint,
        DateTimeOffset now, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            INSERT INTO integration.execution_claims (
                payment_reference, claim_id, intent_id, biller_id, service_id, bill_reference,
                principal, request_fingerprint, actor, correlation_id, claimed_at_utc)
            VALUES (@payment_reference, @claim_id, @intent_id, @biller_id, @service_id,
                @bill_reference, @principal, @fingerprint, CAST(@actor AS jsonb),
                @correlation_id, @claimed_at_utc)
            ON CONFLICT (payment_reference) DO NOTHING
            """, transaction);
        command.Parameters.AddWithValue("payment_reference", request.PaymentReference);
        command.Parameters.AddWithValue("claim_id", claimId);
        command.Parameters.AddWithValue("intent_id", request.IntentId);
        command.Parameters.AddWithValue("biller_id", request.Service.BillerId);
        command.Parameters.AddWithValue("service_id", request.Service.ServiceId);
        command.Parameters.AddWithValue("bill_reference", request.BillReference);
        command.Parameters.AddWithValue("principal", request.Principal.Amount);
        command.Parameters.AddWithValue("fingerprint", fingerprint);
        command.Parameters.AddWithValue("actor", JsonSerializer.Serialize(request.Actor));
        command.Parameters.AddWithValue("correlation_id", request.Actor.CorrelationId);
        command.Parameters.AddWithValue("claimed_at_utc", now);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    internal async Task<StoredExecutionClaim?> GetClaimAsync(string paymentReference,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT claim_id, request_fingerprint, dispatch_state
            FROM integration.execution_claims WHERE payment_reference = @payment_reference
            """, transaction);
        command.Parameters.AddWithValue("payment_reference", paymentReference);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new StoredExecutionClaim(reader.GetGuid(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    internal async Task<bool> TryStartAsync(Guid claimId, string paymentReference, string fingerprint,
        DateTimeOffset now, ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            UPDATE integration.execution_claims
            SET dispatch_state = 'started', started_at_utc = @started_at_utc
            WHERE claim_id = @claim_id AND payment_reference = @payment_reference
                AND request_fingerprint = @fingerprint AND dispatch_state = 'claimed'
            """, transaction);
        command.Parameters.AddWithValue("claim_id", claimId);
        command.Parameters.AddWithValue("payment_reference", paymentReference);
        command.Parameters.AddWithValue("fingerprint", fingerprint);
        command.Parameters.AddWithValue("started_at_utc", now);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    internal async Task SaveEvidenceAsync(Guid claimId, OutcomeEvidence evidence,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        // Serialize provider-reference binding with callbacks, including an accepted
        // response that arrives after a final callback has already committed.
        await using (var lockClaim = commands.CreateCommand("""
            SELECT 1 FROM integration.execution_claims WHERE claim_id = @claim_id FOR UPDATE
            """, transaction))
        {
            lockClaim.Parameters.AddWithValue("claim_id", claimId);
            if (await lockClaim.ExecuteScalarAsync(cancellationToken) is null)
            {
                throw new InvalidOperationException("Execution claim is missing.");
            }
        }

        if (evidence.ExternalReference is { } external)
        {
            await using var bound = commands.CreateCommand("""
                SELECT observation->>'ExternalReference' FROM integration.outcome_evidence
                WHERE payment_reference = @payment_reference
                  AND observation->>'ExternalReference' IS NOT NULL
                ORDER BY received_at_utc, evidence_id LIMIT 1
                """, transaction);
            bound.Parameters.AddWithValue("payment_reference", evidence.PaymentReference);
            if (await bound.ExecuteScalarAsync(cancellationToken) is string prior && prior != external)
            {
                throw new InvalidOperationException("Conflicting provider reference for execution claim.");
            }
        }

        await using var command = commands.CreateCommand("""
            INSERT INTO integration.outcome_evidence (
                evidence_id, payment_reference, claim_id, observation, received_at_utc)
            VALUES (@evidence_id, @payment_reference, @claim_id, CAST(@observation AS jsonb),
                @received_at_utc)
            """, transaction);
        command.Parameters.AddWithValue("evidence_id", evidence.EvidenceId);
        command.Parameters.AddWithValue("payment_reference", evidence.PaymentReference);
        command.Parameters.AddWithValue("claim_id", claimId);
        command.Parameters.AddWithValue("observation", JsonSerializer.Serialize(evidence));
        command.Parameters.AddWithValue("received_at_utc", evidence.ReceivedAtUtc);
        await command.ExecuteNonQueryAsync(cancellationToken);

        if (evidence.IsAuthoritative && evidence.Outcome is BillerOutcome.Confirmed or BillerOutcome.Refused)
        {
            await using var deactivate = commands.CreateCommand("""
                UPDATE integration.recovery_episodes SET active = false
                WHERE payment_reference = @payment_reference AND active = true
                """, transaction);
            deactivate.Parameters.AddWithValue("payment_reference", evidence.PaymentReference);
            await deactivate.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    internal async Task<Money?> GetExpectedPrincipalAsync(string paymentReference, ServiceKey service,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT principal FROM integration.execution_claims
            WHERE payment_reference = @payment_reference AND biller_id = @biller_id
                AND service_id = @service_id
            """, transaction);
        command.Parameters.AddWithValue("payment_reference", paymentReference);
        command.Parameters.AddWithValue("biller_id", service.BillerId);
        command.Parameters.AddWithValue("service_id", service.ServiceId);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is decimal amount ? new Money(amount) : null;
    }

    internal async Task<string?> GetBoundExternalReferenceAsync(string paymentReference,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT observation->>'ExternalReference' FROM integration.outcome_evidence
            WHERE payment_reference = @payment_reference
              AND observation->>'ExternalReference' IS NOT NULL
            ORDER BY received_at_utc, evidence_id LIMIT 1
            """, transaction);
        command.Parameters.AddWithValue("payment_reference", paymentReference);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    internal async Task<OutcomeEvidence?> GetEvidenceAsync(Guid evidenceId,
        ITransactionContext transaction, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand("""
            SELECT observation::text FROM integration.outcome_evidence WHERE evidence_id = @evidence_id
            """, transaction);
        command.Parameters.AddWithValue("evidence_id", evidenceId);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string json ? JsonSerializer.Deserialize<OutcomeEvidence>(json) : null;
    }

    internal async Task<List<StoredHistoryRow>> GetHistoryAsync(string paymentReference, int take,
        DateTimeOffset? beforeTime, Guid? beforeId, ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var filter = beforeTime is null ? "" :
            "AND (received_at_utc < @before_time OR (received_at_utc = @before_time AND evidence_id < @before_id))";
        await using var command = commands.CreateCommand($"""
            SELECT observation::text, received_at_utc FROM integration.outcome_evidence
            WHERE payment_reference = @reference {filter}
            ORDER BY received_at_utc DESC, evidence_id DESC LIMIT @take
            """, transaction);
        command.Parameters.AddWithValue("reference", paymentReference);
        command.Parameters.AddWithValue("take", take);
        if (beforeTime is { } time)
        {
            command.Parameters.AddWithValue("before_time", time.ToUniversalTime());
            command.Parameters.AddWithValue("before_id", beforeId!.Value);
        }

        var evidence = new List<StoredHistoryRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var observation = JsonSerializer.Deserialize<OutcomeEvidence>(reader.GetString(0))
                ?? throw new InvalidOperationException("Stored outcome evidence is invalid.");
            evidence.Add(new StoredHistoryRow(observation,
                new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc))));
        }

        return evidence;
    }
}
