using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Jobs;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Application;

internal sealed class BillerExecutionApi(
    ExecutionRepository repository,
    RecoveryRepository recovery,
    ITransactionCoordinator coordinator,
    IEventPublisher events,
    IJobScheduler jobs,
    IClock clock,
    BillerAdapterRegistry adapters) : IBillerExecutionApi
{
    internal const string OutcomeEventType = nameof(BillerOutcomeObservedV1);

    public async Task<Result<ExecutionClaim>> ClaimExecutionAsync(ExecutionRequest request,
        ITransactionContext transaction, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Valid(request))
        {
            return Result<ExecutionClaim>.Failure(ErrorCode.InvalidInput,
                request.Actor?.CorrelationId is { Length: > 0 } correlation ? correlation : Guid.NewGuid().ToString("N"));
        }

        if (adapters.ForService(request.Service) is null)
        {
            return Result<ExecutionClaim>.Failure(ErrorCode.BillerUnavailable, request.Actor.CorrelationId);
        }

        var fingerprint = ExecutionRepository.Fingerprint(request);
        var claimId = Guid.NewGuid();
        if (await repository.TryClaimAsync(request, claimId, fingerprint, clock.UtcNow, transaction, cancellationToken))
        {
            return Result<ExecutionClaim>.Success(new ExecutionClaim(claimId,
                ExecutionClaimStatus.NewlyAcquired,
                new NewlyAcquiredExecutionClaim(claimId, request.PaymentReference)), request.Actor.CorrelationId);
        }

        var existing = await repository.GetClaimAsync(request.PaymentReference, transaction, cancellationToken)
            ?? throw new InvalidOperationException("The conflicting execution claim disappeared.");
        if (existing.Fingerprint != fingerprint)
        {
            return Result<ExecutionClaim>.Failure(ErrorCode.IdempotencyConflict, request.Actor.CorrelationId);
        }

        return Result<ExecutionClaim>.Success(new ExecutionClaim(existing.ClaimId,
            ExecutionClaimStatus.PreviouslyClaimed, Authorization: null), request.Actor.CorrelationId);
    }

    public async Task<Result<DispatchResult>> DispatchClaimedPaymentAsync(
        DispatchClaimedPaymentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var request = command.Request;
        if (!Valid(request) || command.Authorization is null ||
            command.Authorization.PaymentReference != request.PaymentReference)
        {
            return Result<DispatchResult>.Failure(ErrorCode.InvalidInput,
                request?.Actor?.CorrelationId is { Length: > 0 } correlation ? correlation : Guid.NewGuid().ToString("N"));
        }

        var selected = adapters.ForService(request.Service);
        if (selected is null)
        {
            return Result<DispatchResult>.Failure(ErrorCode.BillerUnavailable, request.Actor.CorrelationId);
        }

        // The coordinator rejects nesting in T2. A committed compare-and-swap fences every replay
        // before the first byte can be sent. A crash after this point requires status recovery.
        var started = await coordinator.ExecuteAsync(async (transaction, ct) =>
            TransactionDecision<bool>.Commit(await repository.TryStartAsync(
                command.Authorization.ClaimId, request.PaymentReference,
                ExecutionRepository.Fingerprint(request), clock.UtcNow, transaction, ct)), cancellationToken);
        if (!started)
        {
            return Result<DispatchResult>.Failure(ErrorCode.InvalidTransition, request.Actor.CorrelationId);
        }

        // Do not propagate caller cancellation after the attempt has been durably marked started.
        // HTTP has its own finite timeout, and this execution is never retried.
        var evidence = await selected.Adapter.ExecuteAsync(request, CancellationToken.None);
        var persisted = await coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            await repository.SaveEvidenceAsync(command.Authorization.ClaimId, evidence, transaction, ct);
            await events.EnqueueAsync(new EventEnvelope<BillerOutcomeObservedV1>(
                new EventMetadata(evidence.EvidenceId, OutcomeEventType, 1, evidence.ReceivedAtUtc,
                    "integration", request.Actor.CorrelationId, AggregateReference: request.PaymentReference),
                new BillerOutcomeObservedV1(evidence)), transaction, ct);
            if (selected.ConfirmationDeadline is { } deadline && evidence.Outcome == BillerOutcome.Accepted)
            {
                await jobs.ScheduleAsync(new ScheduledJob<ConfirmationDeadlineDueV1>(
                    RecoverySchedule.ConfirmationKey(request.PaymentReference),
                    nameof(ConfirmationDeadlineDueV1), 1,
                    clock.UtcNow + deadline,
                    new ConfirmationDeadlineDueV1(request.PaymentReference, request.Service),
                    request.Actor, 3, TimeSpan.FromSeconds(10)), transaction, ct);
            }
            return TransactionDecision<bool>.Commit(true);
        }, CancellationToken.None);
        if (!persisted)
        {
            throw new InvalidOperationException("The execution observation did not commit.");
        }

        var status = evidence.Outcome switch
        {
            BillerOutcome.Confirmed or BillerOutcome.Refused when evidence.IsAuthoritative =>
                DispatchStatus.DefinitiveOutcome,
            BillerOutcome.Accepted => DispatchStatus.AcceptedPendingConfirmation,
            _ => DispatchStatus.Inconclusive
        };
        return Result<DispatchResult>.Success(
            new DispatchResult(command.Authorization.ClaimId, status, evidence), request.Actor.CorrelationId);
    }

    public async Task<Result<ScheduleAck>> ScheduleStatusQueriesAsync(ScheduleStatusQueriesCommand command,
        ITransactionContext transaction, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        var correlation = command.Actor?.CorrelationId ?? Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(command.PaymentReference) || adapters.ForService(command.Service) is null ||
            string.IsNullOrWhiteSpace(command.Actor?.CorrelationId) ||
            command.UnknownSinceUtc <= DateTimeOffset.UnixEpoch)
        {
            return Result<ScheduleAck>.Failure(ErrorCode.InvalidInput, correlation);
        }

        var claim = await recovery.LockClaimAsync(command.PaymentReference, transaction, cancellationToken);
        if (claim is null || claim.Service != command.Service)
        {
            return Result<ScheduleAck>.Failure(ErrorCode.NotFound, correlation);
        }

        if (claim.DispatchState != "started")
        {
            return Result<ScheduleAck>.Failure(ErrorCode.InvalidTransition, correlation);
        }

        var existing = await recovery.ExistingEpisodeAsync(command.PaymentReference, transaction, cancellationToken);
        if (existing is { } prior && prior != command.UnknownSinceUtc.ToUniversalTime())
        {
            return Result<ScheduleAck>.Failure(ErrorCode.IdempotencyConflict, correlation);
        }

        if (existing is not null)
        {
            return Result<ScheduleAck>.Success(new ScheduleAck(command.PaymentReference,
                command.UnknownSinceUtc.ToUniversalTime(), true), correlation);
        }

        if (!await recovery.HasUnknownAsync(command.PaymentReference, transaction, cancellationToken) ||
            await recovery.HasFinalAsync(command.PaymentReference, transaction, cancellationToken))
        {
            return Result<ScheduleAck>.Failure(ErrorCode.InvalidTransition, correlation);
        }

        var inserted = await recovery.InsertEpisodeAsync(command.PaymentReference, command.UnknownSinceUtc,
            transaction, cancellationToken);
        for (var slot = 1; slot <= 3; slot++)
        {
            await jobs.ScheduleAsync(new ScheduledJob<StatusCheckDueV1>(
                RecoverySchedule.StatusKey(command.PaymentReference, command.UnknownSinceUtc, slot),
                nameof(StatusCheckDueV1), 1,
                RecoverySchedule.StatusDue(command.UnknownSinceUtc, slot),
                new StatusCheckDueV1(command.PaymentReference, command.Service,
                    command.UnknownSinceUtc.ToUniversalTime(), slot),
                claim.Actor, 3, TimeSpan.FromSeconds(10)), transaction, cancellationToken);
        }

        return Result<ScheduleAck>.Success(new ScheduleAck(command.PaymentReference,
            command.UnknownSinceUtc.ToUniversalTime(), !inserted), correlation);
    }

    private static bool Valid(ExecutionRequest? request) =>
        request is { Actor: not null, Inputs: not null } &&
        !string.IsNullOrWhiteSpace(request.PaymentReference) &&
        !string.IsNullOrWhiteSpace(request.BillReference) &&
        !string.IsNullOrWhiteSpace(request.Actor.CorrelationId) &&
        request.Service.BillerId != Guid.Empty && request.Service.ServiceId != Guid.Empty &&
        request.IntentId != Guid.Empty && request.Principal.Amount == decimal.Round(request.Principal.Amount, 2);

}
