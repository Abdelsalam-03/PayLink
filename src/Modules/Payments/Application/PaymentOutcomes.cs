using Microsoft.Extensions.Logging;
using PayLink.AccountsWallet.Contracts.Commands;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Fees.Contracts.Commands;
using PayLink.Fraud.Contracts.Commands;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Contracts.Events;
using PayLink.Payments.Contracts.Interfaces;
using PayLink.Payments.Domain;
using PayLink.Payments.Infrastructure;

namespace PayLink.Payments.Application;

/// <summary>T3 (capture), T4 (release) and T5 (Unknown). The caller owns the transaction.</summary>
internal sealed class PaymentOutcomes(
    PaymentRepository repository,
    PaymentDependencies dependencies,
    PaymentLog log,
    IClock clock) : IPaymentOutcomeHandler
{
    public async Task<Result<PaymentResult>> ApplyBillerOutcomeAsync(
        OutcomeEvidence evidence, ITransactionContext transaction, CancellationToken cancellationToken = default)
    {
        try
        {
            return await ApplyAsync(evidence, transaction, cancellationToken);
        }
        catch (PaymentStepException exception)
        {
            // Writes may be partial here, so the caller must roll back.
            return Result<PaymentResult>.Failure(exception.Code, evidence.CorrelationId);
        }
    }

    /// <summary>A returned failure means nothing was written; a thrown failure needs a rollback.</summary>
    internal async Task<Result<PaymentResult>> ApplyAsync(
        OutcomeEvidence evidence, ITransactionContext tx, CancellationToken ct, ActorContext? resolver = null)
    {
        var payment = await repository.GetAsync(evidence.PaymentReference, tx, ct, forUpdate: true);
        if (payment is null)
        {
            return Result<PaymentResult>.Failure(ErrorCode.NotFound, evidence.CorrelationId);
        }

        if (evidence.Service != payment.Service || (evidence.Principal is { } amount && amount != payment.Principal))
        {
            return Result<PaymentResult>.Failure(ErrorCode.InvalidInput, evidence.CorrelationId);
        }

        var definitive = evidence.IsAuthoritative
            && evidence.Outcome is BillerOutcome.Confirmed or BillerOutcome.Refused;
        var actor = resolver ?? new ActorContext(null, ActorRole.System, payment.CorrelationId, payment.Initiator);

        if (PaymentState.For(payment.Status).IsFinal)
        {
            var agrees = !definitive
                || (evidence.Outcome == BillerOutcome.Confirmed) == (payment.Status == PaymentStatus.Completed);
            if (!agrees)
            {
                await log.WriteAsync(payment, "ContradictoryOutcomeIgnored", Identity(actor),
                    $"Evidence {evidence.EvidenceId} contradicts the final state.", tx, ct);
            }

            return PaymentConfirmation.ToResult(payment, evidence.CorrelationId);
        }

        if (payment.Status is not (PaymentStatus.SentToBiller or PaymentStatus.Unknown))
        {
            return Result<PaymentResult>.Failure(ErrorCode.InvalidTransition, evidence.CorrelationId);
        }

        if (definitive)
        {
            payment = evidence.Outcome == BillerOutcome.Confirmed
                ? await CompleteAsync(payment, evidence, actor, tx, ct)
                : await RefundAsync(payment, evidence, actor, tx, ct);
        }
        else if (evidence.Outcome != BillerOutcome.Accepted && payment.Status == PaymentStatus.SentToBiller)
        {
            payment = await MarkUnknownAsync(payment, "The biller gave no definitive answer.", tx, ct);
        }

        return PaymentConfirmation.ToResult(payment, evidence.CorrelationId);
    }

    internal async Task<PaymentRecord> MarkUnknownAsync(
        PaymentRecord payment, string detail, ITransactionContext tx, CancellationToken ct)
    {
        var actor = new ActorContext(null, ActorRole.System, payment.CorrelationId, payment.Initiator);
        var unknown = payment.Move(PaymentStatus.Unknown, clock.UtcNow);
        await log.WriteAsync(unknown, "Unknown", Identity(actor), detail, tx, ct);
        PaymentStepException.Require(await dependencies.Execution.ScheduleStatusQueriesAsync(
            new ScheduleStatusQueriesCommand(unknown.Reference, unknown.Service, unknown.UnknownSinceUtc!.Value, actor),
            tx, ct));
        await log.PublishAsync(unknown, new PaymentUnknownV1(unknown.Reference, unknown.Service, unknown.Principal,
            unknown.Status, unknown.UnknownSinceUtc.Value, unknown.Version), tx, ct);
        return unknown;
    }

    private async Task<PaymentRecord> CompleteAsync(
        PaymentRecord payment, OutcomeEvidence evidence, ActorContext actor, ITransactionContext tx, CancellationToken ct)
    {
        var commission = payment.Commission is { Amount: > 0 } value ? value : (Money?)null;
        PaymentStepException.Require(await dependencies.Wallet.CaptureFundsAsync(new CaptureRequest(
            payment.HoldId!.Value, payment.Reference, payment.Service.BillerId, payment.Principal, payment.Fee,
            commission is { } allocated ? new CommissionAllocation(payment.PayerWalletId, allocated) : null,
            actor, new OperationKey($"capture:{payment.Reference}")), tx, ct));
        if (commission is { } earned)
        {
            PaymentStepException.Require(await dependencies.Commissions.RecordCommissionAsync(
                new RecordCommissionCommand(payment.Reference, payment.PayerAccountId, payment.Fee,
                    payment.CommissionRate!.Value, earned, new OperationKey($"commission:{payment.Reference}")), tx, ct));
        }

        PaymentStepException.Require(await dependencies.Fraud.FinalizeLimitAsync(new FinalizeLimitCommand(
            payment.ReservationId!.Value, payment.Reference, new OperationKey($"limit:{payment.Reference}")), tx, ct));

        var completed = payment.Move(PaymentStatus.Completed, clock.UtcNow) with { HoldStatus = HoldStatus.Captured };
        await log.WriteAsync(completed, "Completed", Identity(actor), $"Evidence {evidence.EvidenceId}.", tx, ct);
        await PublishOutcomeAsync(completed, PaymentTerminalOutcome.Completed, tx, ct);
        return completed;
    }

    private async Task<PaymentRecord> RefundAsync(
        PaymentRecord payment, OutcomeEvidence evidence, ActorContext actor, ITransactionContext tx, CancellationToken ct)
    {
        PaymentStepException.Require(await dependencies.Wallet.ReleaseFundsAsync(new ReleaseFundsRequest(
            payment.HoldId!.Value, payment.Reference, evidence.EvidenceId,
            new OperationKey($"release:{payment.Reference}"), actor), tx, ct));
        PaymentStepException.Require(await dependencies.Fraud.ReleaseLimitAsync(new ReleaseLimitCommand(
            payment.ReservationId!.Value, payment.Reference, new OperationKey($"limit:{payment.Reference}")), tx, ct));

        var failed = payment.Move(PaymentStatus.Failed, clock.UtcNow) with { ReasonCode = ErrorCode.BillerUnavailable };
        await log.WriteAsync(failed, "Failed", Identity(actor), $"Refused. Evidence {evidence.EvidenceId}.", tx, ct);
        var refunded = failed.Move(PaymentStatus.Refunded, clock.UtcNow) with { HoldStatus = HoldStatus.Released };
        await log.WriteAsync(refunded, "Refunded", Identity(actor), "Held funds released.", tx, ct);
        await PublishOutcomeAsync(refunded, PaymentTerminalOutcome.Refunded, tx, ct);
        return refunded;
    }

    private Task PublishOutcomeAsync(
        PaymentRecord p, PaymentTerminalOutcome outcome, ITransactionContext tx, CancellationToken ct) =>
        log.PublishAsync(p, new PaymentOutcomeV1(p.Reference, p.Version, p.Service, p.BillerName, p.ServiceName,
            outcome, p.Principal, p.Fee, p.Total, p.Commission, p.PayerAccountId, p.BeneficiaryContactReference,
            clock.UtcNow, p.ReasonCode), tx, ct);

    private static ActorIdentity Identity(ActorContext actor) => new(actor.AccountId, actor.Role);
}

internal sealed class BillerOutcomeHandler(PaymentOutcomes outcomes, ILogger<BillerOutcomeHandler> logger)
    : IEventHandler<BillerOutcomeObservedV1>
{
    public async Task HandleAsync(
        EventEnvelope<BillerOutcomeObservedV1> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        var evidence = message.Payload.Evidence;
        // PaymentStepException propagates, which rolls back and retries the delivery.
        var result = await outcomes.ApplyAsync(evidence, transaction, cancellationToken);
        if (!result.IsSuccess)
        {
            logger.LogWarning("Ignored biller evidence {EvidenceId}: {Error}.", evidence.EvidenceId, result.Error);
        }
    }
}

internal sealed record DispatchPaymentV1(string PaymentReference);

/// <summary>T2 claims the single execution attempt, then sends with no transaction open (FR-13).</summary>
internal sealed class PaymentDispatcher(
    PaymentRepository repository,
    PaymentDependencies dependencies,
    PaymentLog log,
    PaymentOutcomes outcomes,
    ITransactionCoordinator coordinator,
    IClock clock) : IJobHandler<DispatchPaymentV1>
{
    public async Task HandleAsync(ScheduledJob<DispatchPaymentV1> job, CancellationToken cancellationToken = default)
    {
        var reference = job.Payload.PaymentReference;
        var claimed = await coordinator.ExecuteAsync(
            (tx, ct) => ClaimAsync(reference, job.Actor, tx, ct), cancellationToken);
        if (claimed is null)
        {
            return;
        }

        var (command, correlation) = claimed.Value;
        OutcomeEvidence? evidence = null;
        DispatchStatus status = DispatchStatus.Inconclusive;
        try
        {
            var sent = await dependencies.Execution.DispatchClaimedPaymentAsync(command, cancellationToken);
            if (sent.IsSuccess)
            {
                (status, evidence) = (sent.Value!.Status, sent.Value.Evidence);
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // It may have reached the biller, so it is Unknown and never sent again.
        }

        if (status == DispatchStatus.AcceptedPendingConfirmation)
        {
            return;
        }

        await coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var applied = false;
            if (status == DispatchStatus.DefinitiveOutcome && evidence is not null
                && evidence.PaymentReference == reference)
            {
                applied = (await outcomes.ApplyAsync(evidence, tx, ct)).IsSuccess;
            }

            var current = await repository.GetAsync(reference, tx, ct, forUpdate: true);
            if (!applied && current?.Status == PaymentStatus.SentToBiller)
            {
                await outcomes.MarkUnknownAsync(current, "No usable answer to the live request.", tx, ct);
            }

            return TransactionDecision<bool>.Commit(true);
        }, cancellationToken);
    }

    private async Task<TransactionDecision<(DispatchClaimedPaymentCommand, string)?>> ClaimAsync(
        string reference, ActorContext actor, ITransactionContext tx, CancellationToken ct)
    {
        var none = TransactionDecision<(DispatchClaimedPaymentCommand, string)?>.Commit(null);
        var payment = await repository.GetAsync(reference, tx, ct, forUpdate: true);
        if (payment?.Status == PaymentStatus.SentToBiller)
        {
            // A retried job means an earlier attempt was interrupted: recover by status query only.
            await outcomes.MarkUnknownAsync(payment, "Dispatch was interrupted.", tx, ct);
            return none;
        }

        if (payment?.Status != PaymentStatus.FundsHeld)
        {
            return none;
        }

        var request = new ExecutionRequest(payment.Reference, payment.Service, payment.BillReference, payment.Inputs,
            payment.Principal, actor, Guid.NewGuid());
        var claim = PaymentStepException.Require(
            await dependencies.Execution.ClaimExecutionAsync(request, tx, ct));
        var sent = payment.Move(PaymentStatus.SentToBiller, clock.UtcNow);
        await log.WriteAsync(sent, "SentToBiller", new ActorIdentity(null, ActorRole.System),
            "Execution attempt claimed.", tx, ct);

        if (claim.Authorization is null)
        {
            await outcomes.MarkUnknownAsync(sent, "Execution was already claimed.", tx, ct);
            return none;
        }

        return TransactionDecision<(DispatchClaimedPaymentCommand, string)?>.Commit(
            (new DispatchClaimedPaymentCommand(claim.Authorization, request), payment.CorrelationId));
    }
}
