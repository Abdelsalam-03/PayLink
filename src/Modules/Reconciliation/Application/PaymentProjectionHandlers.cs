using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Payments.Contracts.Events;
using PayLink.Reconciliation.Domain;

namespace PayLink.Reconciliation.Application;

internal sealed class PaymentHeldProjectionHandler(IReconciliationRepository repository)
    : IEventHandler<PaymentHeldV1>
{
    public Task HandleAsync(
        EventEnvelope<PaymentHeldV1> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        var p = message.Payload;
        return repository.UpsertPaymentProjectionAsync(
            new PaymentProjectionRecord(p.PaymentReference, p.Service, p.Principal, p.Status, p.AggregateVersion, p.OccurredAtUtc),
            transaction,
            cancellationToken);
    }
}

internal sealed class PaymentUnknownProjectionHandler(IReconciliationRepository repository)
    : IEventHandler<PaymentUnknownV1>
{
    public Task HandleAsync(
        EventEnvelope<PaymentUnknownV1> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        var p = message.Payload;
        return repository.UpsertPaymentProjectionAsync(
            new PaymentProjectionRecord(p.PaymentReference, p.Service, p.Principal, p.Status, p.AggregateVersion, p.UnknownSinceUtc),
            transaction,
            cancellationToken);
    }
}

internal sealed class PaymentOutcomeProjectionHandler(IReconciliationRepository repository)
    : IEventHandler<PaymentOutcomeV1>
{
    public Task HandleAsync(
        EventEnvelope<PaymentOutcomeV1> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        var p = message.Payload;
        var status = p.Outcome == PaymentTerminalOutcome.Completed
            ? PaymentStatus.Completed
            : PaymentStatus.Refunded;
        return repository.UpsertPaymentProjectionAsync(
            new PaymentProjectionRecord(p.PaymentReference, p.Service, p.Principal, status, p.AggregateVersion, p.OccurredAtUtc),
            transaction,
            cancellationToken);
    }
}
