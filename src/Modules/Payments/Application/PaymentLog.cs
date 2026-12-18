using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Payments.Domain;
using PayLink.Payments.Infrastructure;

namespace PayLink.Payments.Application;

/// <summary>Writes a transition's state, history and audit, and enqueues events, in the caller's transaction.</summary>
internal sealed class PaymentLog(
    PaymentRepository repository,
    PaymentDependencies dependencies,
    IEventPublisher events,
    IClock clock)
{
    public async Task WriteAsync(
        PaymentRecord payment, string type, ActorIdentity actor, string detail,
        ITransactionContext tx, CancellationToken ct)
    {
        await repository.SaveAsync(payment, tx, ct);
        await repository.AddEventAsync(payment, type, actor, clock.UtcNow, detail, tx, ct);
        PaymentStepException.Require(await dependencies.Audit.AppendSecurityOrLifecycleAsync(
            new SecurityOrLifecycleAuditRecord(actor, $"Payment{type}", new AuditTarget("Payment", payment.Reference),
                payment.Reference, clock.UtcNow, detail, payment.CorrelationId), tx, ct));
    }

    public Task PublishAsync<T>(PaymentRecord payment, T payload, ITransactionContext tx, CancellationToken ct) =>
        events.EnqueueAsync(new EventEnvelope<T>(new EventMetadata(Guid.NewGuid(), typeof(T).Name, 1, clock.UtcNow,
            "PayLink.Payments", payment.CorrelationId, null, payment.Reference, payment.Version), payload), tx, ct);
}
