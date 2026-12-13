using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Application;

internal sealed class BillerExecutionApi(
    ExecutionRepository repository,
    ITransactionCoordinator coordinator,
    IEventPublisher events,
    IClock clock,
    ElectroCoV1Configuration configuration,
    ElectroCoV1Adapter electroCo,
    AquaCoConfiguration aquaConfiguration,
    AquaCoAdapter aquaCo,
    TopUpNetConfiguration topupConfiguration,
    TopUpNetAdapter topup) : IBillerExecutionApi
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

        if (!Supported(request.Service))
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

        if (!Supported(request.Service))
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
        var evidence = aquaConfiguration.Service == request.Service
            ? await aquaCo.ExecuteAsync(request, CancellationToken.None)
            : topupConfiguration.Service == request.Service
                ? await topup.ExecuteAsync(request, CancellationToken.None)
            : await electroCo.ExecuteAsync(request, CancellationToken.None);
        var persisted = await coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            await repository.SaveEvidenceAsync(command.Authorization.ClaimId, evidence, transaction, ct);
            await events.EnqueueAsync(new EventEnvelope<BillerOutcomeObservedV1>(
                new EventMetadata(evidence.EvidenceId, OutcomeEventType, 1, evidence.ReceivedAtUtc,
                    "integration", request.Actor.CorrelationId, AggregateReference: request.PaymentReference),
                new BillerOutcomeObservedV1(evidence)), transaction, ct);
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

    public Task<Result<ScheduleAck>> ScheduleStatusQueriesAsync(ScheduleStatusQueriesCommand command,
        ITransactionContext transaction, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<ScheduleAck>.Failure(ErrorCode.TransientInfrastructureError,
            command.Actor.CorrelationId));

    private static bool Valid(ExecutionRequest? request) =>
        request is { Actor: not null, Inputs: not null } &&
        !string.IsNullOrWhiteSpace(request.PaymentReference) &&
        !string.IsNullOrWhiteSpace(request.BillReference) &&
        !string.IsNullOrWhiteSpace(request.Actor.CorrelationId) &&
        request.Service.BillerId != Guid.Empty && request.Service.ServiceId != Guid.Empty &&
        request.IntentId != Guid.Empty && request.Principal.Amount == decimal.Round(request.Principal.Amount, 2);

    private bool Supported(ServiceKey service) =>
        configuration.Service == service || aquaConfiguration.Service == service ||
        topupConfiguration.Service == service;
}
