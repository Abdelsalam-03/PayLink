using System.Collections.Immutable;
using System.Text.Json;
using PayLink.AccountsWallet.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Notifications.Contracts;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Notifications.Contracts.Interfaces;
using PayLink.Notifications.Contracts.Queries;
using PayLink.Notifications.Domain;

namespace PayLink.Notifications.Application;

internal sealed class NotificationsService(
    INotificationRepository repository,
    IJobScheduler scheduler,
    ITransactionCoordinator coordinator,
    NotificationOptions options,
    IClock clock) : INotificationsApi, IVerificationDelivery
{
    internal const string DeliverJobType = "notifications.deliver";

    public Task<Result<Page<DeliverySnapshot>>> GetDeliveryStatusAsync(
        GetDeliveryStatusQuery query,
        CancellationToken cancellationToken = default)
    {
        if (query.Actor.Role == ActorRole.Anonymous || query.Actor.AccountId is null || query.Actor.AccountId == Guid.Empty)
        {
            return Task.FromResult(Result<Page<DeliverySnapshot>>.Failure(
                ErrorCode.Unauthenticated, query.Actor.CorrelationId));
        }

        if (query.Actor.Role is not (ActorRole.Support or ActorRole.Administrator or ActorRole.System))
        {
            return Task.FromResult(Result<Page<DeliverySnapshot>>.Failure(
                ErrorCode.Forbidden, query.Actor.CorrelationId));
        }

        if (string.IsNullOrWhiteSpace(query.Reference.Value) || query.Page.Limit is < 1 or > 100)
        {
            return Task.FromResult(Result<Page<DeliverySnapshot>>.Failure(
                ErrorCode.InvalidInput, query.Actor.CorrelationId));
        }

        Guid? afterDeliveryId = null;
        if (!string.IsNullOrWhiteSpace(query.Page.Cursor))
        {
            if (!Guid.TryParse(query.Page.Cursor, out var parsed))
            {
                return Task.FromResult(Result<Page<DeliverySnapshot>>.Failure(
                    ErrorCode.InvalidInput, query.Actor.CorrelationId));
            }
            afterDeliveryId = parsed;
        }

        return coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var rows = await repository.ListByReferenceAsync(query.Reference, afterDeliveryId, query.Page.Limit + 1, tx, ct);
            var hasMore = rows.Count > query.Page.Limit;
            var items = rows.Take(query.Page.Limit).Select(r => r.ToSnapshot()).ToImmutableArray();
            var nextCursor = hasMore ? items[^1].DeliveryId.ToString("D") : null;
            var page = new Page<DeliverySnapshot>(items, query.Page, nextCursor);
            return TransactionDecision<Result<Page<DeliverySnapshot>>>.Rollback(
                Result<Page<DeliverySnapshot>>.Success(page, query.Actor.CorrelationId));
        }, cancellationToken);
    }

    public Task<Result<DeliveryIntent>> EnqueueVerificationAsync(
        VerificationRequestedV1 request,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default) =>
        EnqueueVerificationInternalAsync(request, null, Guid.NewGuid().ToString("N"), transaction, cancellationToken);

    internal async Task<Result<DeliveryIntent>> EnqueueVerificationInternalAsync(
        VerificationRequestedV1 request,
        Guid? sourceEventId,
        string correlationId,
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (request.VerificationRequestId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.RecipientReference)
            || string.IsNullOrWhiteSpace(request.ProtectedTemplateDataReference))
        {
            return Result<DeliveryIntent>.Failure(ErrorCode.InvalidInput, correlationId);
        }

        var rendered = NotificationTemplates.RenderVerification(request);
        var deliveryId = Guid.NewGuid();
        var record = NotificationDeliveryRecord.Create(
            deliveryId,
            new DeliveryReference(DeliveryReferenceKind.Verification, request.VerificationRequestId.ToString("D")),
            sourceEventId,
            NotificationChannel.Sms,
            null,
            request.RecipientReference,
            rendered.TemplateKey,
            JsonSerializer.Serialize(rendered),
            options.GetMaxAttempts(NotificationChannel.Sms),
            clock.UtcNow);

        var created = await repository.TryCreateDeliveryAsync(record, transaction, cancellationToken);
        if (created is not null)
        {
            var job = new ScheduledJob<NotificationDeliveryJobPayload>(
                $"notify:{created.DeliveryId:D}",
                DeliverJobType,
                1,
                clock.UtcNow,
                new NotificationDeliveryJobPayload(created.DeliveryId),
                new ActorContext(null, ActorRole.System, correlationId),
                created.MaxAttempts,
                options.RetryDelay);

            await scheduler.ScheduleAsync(job, transaction, cancellationToken);
        }

        var intentId = created?.DeliveryId ?? deliveryId;
        return Result<DeliveryIntent>.Success(
            new DeliveryIntent(intentId, request.VerificationRequestId, NotificationChannel.Sms),
            correlationId);
    }
}
