using System.Text.Json;
using PayLink.AccountsWallet.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Notifications.Domain;
using PayLink.Payments.Contracts.Events;

namespace PayLink.Notifications.Application;

internal sealed class VerificationRequestedHandler(NotificationsService service) : IEventHandler<VerificationRequestedV1>
{
    public Task HandleAsync(
        EventEnvelope<VerificationRequestedV1> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default) =>
        service.EnqueueVerificationInternalAsync(
            message.Payload,
            message.Metadata.EventId,
            message.Metadata.CorrelationId,
            transaction,
            cancellationToken);
}

internal sealed class PaymentOutcomeNotificationHandler(
    INotificationRepository repository,
    IJobScheduler scheduler,
    NotificationOptions options,
    IClock clock) : IEventHandler<PaymentOutcomeV1>
{
    public async Task HandleAsync(
        EventEnvelope<PaymentOutcomeV1> message,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        var payload = message.Payload;
        var rendered = NotificationTemplates.RenderPaymentOutcome(payload);
        var templateJson = JsonSerializer.Serialize(rendered);
        var reference = new DeliveryReference(DeliveryReferenceKind.Payment, payload.PaymentReference);
        var smsDestination = string.IsNullOrWhiteSpace(payload.ProtectedBeneficiaryContactReference)
            ? $"account:{payload.PayerAccountId:D}"
            : payload.ProtectedBeneficiaryContactReference;
        var pushDestination = $"account-push:{payload.PayerAccountId:D}";

        var actor = new ActorContext(
            null,
            ActorRole.System,
            message.Metadata.CorrelationId,
            new ActorIdentity(payload.PayerAccountId, ActorRole.Customer));

        await EnqueueChannelAsync(NotificationChannel.Sms, smsDestination, reference, message.Metadata.EventId,
            payload.PayerAccountId, rendered.TemplateKey, templateJson, actor, transaction, cancellationToken);

        await EnqueueChannelAsync(NotificationChannel.Push, pushDestination, reference, message.Metadata.EventId,
            payload.PayerAccountId, rendered.TemplateKey, templateJson, actor, transaction, cancellationToken);
    }

    private async Task EnqueueChannelAsync(
        NotificationChannel channel,
        string destinationReference,
        DeliveryReference reference,
        Guid sourceEventId,
        Guid payerAccountId,
        string templateKey,
        string templateJson,
        ActorContext actor,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        var maxAttempts = options.GetMaxAttempts(channel);
        var record = NotificationDeliveryRecord.Create(
            Guid.NewGuid(),
            reference,
            sourceEventId,
            channel,
            payerAccountId,
            destinationReference,
            templateKey,
            templateJson,
            maxAttempts,
            clock.UtcNow);

        var created = await repository.TryCreateDeliveryAsync(record, transaction, cancellationToken);
        if (created is null)
        {
            return;
        }

        var job = new ScheduledJob<NotificationDeliveryJobPayload>(
            $"notify:{created.DeliveryId:D}",
            NotificationsService.DeliverJobType,
            1,
            clock.UtcNow,
            new NotificationDeliveryJobPayload(created.DeliveryId),
            actor,
            maxAttempts,
            options.RetryDelay);

        await scheduler.ScheduleAsync(job, transaction, cancellationToken);
    }
}
