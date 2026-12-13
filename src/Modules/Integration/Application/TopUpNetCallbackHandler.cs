using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Application;

internal sealed class TopUpNetCallbackHandler(TopUpNetConfiguration configuration,
    CallbackRepository callbacks, ExecutionRepository executions,
    ITransactionCoordinator coordinator, IEventPublisher events, IClock clock) : ICallbackAcceptance
{
    public async Task<CallbackDecision> AcceptCallbackAsync(TopUpNetCallback callback,
        CancellationToken cancellationToken)
    {
        var service = configuration.Service ?? throw new InvalidOperationException("TopUpNet is not configured.");
        return await coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var existing = await callbacks.ExistingReceiptAsync(service.BillerId, callback.EventId, transaction, ct);
            if (existing is not null)
            {
                var decision = existing.Value.Hash == callback.BodyHash &&
                    existing.Value.Reference == callback.ClientRef
                    ? CallbackDecision.Duplicate : CallbackDecision.Conflict;
                return TransactionDecision<CallbackDecision>.Rollback(decision);
            }

            var claim = await callbacks.FindClaimAsync(callback.ClientRef, service.BillerId, transaction, ct);
            if (claim is null || claim.ServiceId != service.ServiceId || claim.DispatchState != "started" ||
                claim.Principal != callback.Principal.Amount ||
                claim.ProviderReference is { } reference && reference != callback.ProviderRef)
            {
                return TransactionDecision<CallbackDecision>.Rollback(CallbackDecision.Unmatched);
            }

            var now = clock.UtcNow;
            var evidence = new OutcomeEvidence(Guid.NewGuid(), callback.ClientRef, service, callback.Outcome,
                true, OutcomeSource.Callback, now, callback.Principal, callback.ProviderRef,
                callback.FailureCode, claim.CorrelationId);
            if (!await callbacks.InsertReceiptAsync(service.BillerId, callback.EventId, callback.BodyHash,
                    evidence.EvidenceId, callback.ClientRef, now, transaction, ct))
            {
                // A concurrent insert for the same event ID won. PostgreSQL's unique key
                // makes that insert visible before this statement completes.
                var winner = await callbacks.ExistingReceiptAsync(service.BillerId, callback.EventId, transaction, ct);
                var decision = winner is { } receipt && receipt.Hash == callback.BodyHash &&
                    receipt.Reference == callback.ClientRef
                    ? CallbackDecision.Duplicate : CallbackDecision.Conflict;
                return TransactionDecision<CallbackDecision>.Rollback(decision);
            }

            await executions.SaveEvidenceAsync(claim.ClaimId, evidence, transaction, ct);
            await events.EnqueueAsync(new EventEnvelope<BillerOutcomeObservedV1>(
                new EventMetadata(evidence.EvidenceId, BillerExecutionApi.OutcomeEventType, 1, now,
                    "integration", claim.CorrelationId, AggregateReference: callback.ClientRef),
                new BillerOutcomeObservedV1(evidence)), transaction, ct);
            return TransactionDecision<CallbackDecision>.Commit(CallbackDecision.Accepted);
        }, cancellationToken);
    }
}
