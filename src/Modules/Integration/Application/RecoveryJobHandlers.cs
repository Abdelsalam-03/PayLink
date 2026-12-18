using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Jobs;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Application;

internal sealed class ConfirmationDeadlineJobHandler(RecoveryRepository recovery,
    ExecutionRepository executions, ITransactionCoordinator coordinator, IEventPublisher events,
    IClock clock) : IJobHandler<ConfirmationDeadlineDueV1>
{
    public Task HandleAsync(ScheduledJob<ConfirmationDeadlineDueV1> job,
        CancellationToken cancellationToken = default) => coordinator.ExecuteAsync(async (transaction, ct) =>
    {
        var payload = job.Payload;
        if (clock.UtcNow < job.DueAtUtc) return TransactionDecision<bool>.Rollback(false);
        var claim = await recovery.LockClaimAsync(payload.PaymentReference, transaction, ct);
        if (claim is null || claim.Service != payload.Service || claim.DispatchState != "started" ||
            !await recovery.HasAcceptedAsync(payload.PaymentReference, transaction, ct) ||
            await recovery.HasFinalAsync(payload.PaymentReference, transaction, ct))
        {
            return TransactionDecision<bool>.Rollback(false);
        }

        var evidenceId = Guid.NewGuid();
        if (!await recovery.InsertDeadlineObservationAsync(payload.PaymentReference, evidenceId, transaction, ct))
        {
            return TransactionDecision<bool>.Rollback(false);
        }

        var now = clock.UtcNow;
        var evidence = new OutcomeEvidence(evidenceId, payload.PaymentReference, payload.Service,
            BillerOutcome.Unknown, false, OutcomeSource.LiveResponse, now, claim.Principal,
            null, "CONFIRMATION_DEADLINE", claim.Actor.CorrelationId);
        await executions.SaveEvidenceAsync(claim.ClaimId, evidence, transaction, ct);
        await RecoveryEvent.EnqueueAsync(events, evidence, transaction, ct);
        return TransactionDecision<bool>.Commit(true);
    }, cancellationToken);
}

internal sealed class StatusCheckJobHandler(RecoveryRepository recovery, ExecutionRepository executions,
    IBillerIntegrationApi integration, ITransactionCoordinator coordinator, IEventPublisher events,
    IClock clock) : IJobHandler<StatusCheckDueV1>
{
    public async Task HandleAsync(ScheduledJob<StatusCheckDueV1> job,
        CancellationToken cancellationToken = default)
    {
        var payload = job.Payload;
        if (payload.Slot is < 1 or > 3 || job.JobKey != RecoverySchedule.StatusKey(
                payload.PaymentReference, payload.UnknownSinceUtc, payload.Slot) ||
            clock.UtcNow < job.DueAtUtc)
        {
            return;
        }

        var attemptId = Guid.NewGuid();
        var admitted = await coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var claim = await recovery.LockClaimAsync(payload.PaymentReference, transaction, ct);
            if (claim is null || claim.Service != payload.Service || claim.DispatchState != "started" ||
                !await recovery.ActiveEpisodeAsync(payload.PaymentReference, payload.UnknownSinceUtc, transaction, ct) ||
                await recovery.HasFinalAsync(payload.PaymentReference, transaction, ct))
            {
                return TransactionDecision<bool>.Rollback(false);
            }

            return TransactionDecision<bool>.Commit(await recovery.InsertStatusAttemptAsync(
                payload.PaymentReference, payload.UnknownSinceUtc, payload.Slot,
                attemptId, clock.UtcNow, transaction, ct));
        }, cancellationToken);
        if (!admitted) return; // One persisted admission authorizes at most one provider request.

        var result = await integration.QueryStatusAsync(new QueryStatusQuery(
            payload.PaymentReference, payload.Service, null, job.Actor.CorrelationId), cancellationToken);
        var observed = result.IsSuccess && result.Value is { } evidence
            ? evidence with { EvidenceId = attemptId, CorrelationId = job.Actor.CorrelationId }
            : new OutcomeEvidence(attemptId, payload.PaymentReference, payload.Service,
                BillerOutcome.Unknown, false, OutcomeSource.StatusQuery, clock.UtcNow,
                null, null, "STATUS_QUERY_FAILED", job.Actor.CorrelationId);

        await coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var claim = await recovery.LockClaimAsync(payload.PaymentReference, transaction, ct);
            if (claim is null || claim.Service != payload.Service ||
                !await recovery.ActiveEpisodeAsync(payload.PaymentReference, payload.UnknownSinceUtc, transaction, ct) ||
                await recovery.HasFinalAsync(payload.PaymentReference, transaction, ct) ||
                !await recovery.MarkStatusObservedAsync(payload.PaymentReference, payload.UnknownSinceUtc,
                    payload.Slot, attemptId, transaction, ct))
            {
                return TransactionDecision<bool>.Rollback(false);
            }

            await executions.SaveEvidenceAsync(claim.ClaimId, observed, transaction, ct);
            await RecoveryEvent.EnqueueAsync(events, observed, transaction, ct);
            return TransactionDecision<bool>.Commit(true);
        }, cancellationToken);
    }
}

internal static class RecoveryEvent
{
    internal static Task EnqueueAsync(IEventPublisher events, OutcomeEvidence evidence,
        ITransactionContext transaction, CancellationToken cancellationToken) =>
        events.EnqueueAsync(new EventEnvelope<BillerOutcomeObservedV1>(
            new EventMetadata(evidence.EvidenceId, BillerExecutionApi.OutcomeEventType, 1,
                evidence.ReceivedAtUtc, "integration", evidence.CorrelationId,
                AggregateReference: evidence.PaymentReference),
            new BillerOutcomeObservedV1(evidence)), transaction, cancellationToken);
}
