using System.Text.Json;
using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Notifications.Domain;

namespace PayLink.Notifications.Application;

internal sealed class NotificationDeliveryJobHandler(
    INotificationRepository repository,
    INotificationChannelSender sender,
    ITransactionCoordinator coordinator,
    IClock clock,
    IAccountsApi? accounts = null) : IJobHandler<NotificationDeliveryJobPayload>
{
    public async Task HandleAsync(
        ScheduledJob<NotificationDeliveryJobPayload> job,
        CancellationToken cancellationToken = default)
    {
        var delivery = await coordinator.ExecuteAsync(async (tx, ct) =>
            TransactionDecision<NotificationDeliveryRecord?>.Rollback(
                await repository.GetByIdAsync(job.Payload.DeliveryId, tx, ct)),
            cancellationToken);

        if (delivery is null || delivery.State != DeliveryState.Pending)
        {
            return;
        }

        var resolvedDestination = delivery.DestinationReference;
        if (resolvedDestination.StartsWith("account:", StringComparison.Ordinal)
            || resolvedDestination.StartsWith("account-push:", StringComparison.Ordinal))
        {
            if (accounts is null || delivery.RecipientAccountId is null)
            {
                await RecordTerminalUnavailableAsync(delivery, "recipient_lookup_unavailable", cancellationToken);
                return;
            }

            BuildingBlocks.Contracts.Common.Result<AccountsWallet.Contracts.DTOs.AccountSnapshot> accountResult;
            try
            {
                accountResult = await accounts.GetAccountAsync(
                    new GetAccountQuery(job.Actor, delivery.RecipientAccountId.Value),
                    transaction: null,
                    cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                await RecordFailureAsync(delivery, ex.GetType().Name, cancellationToken);
                return;
            }

            if (!accountResult.IsSuccess || accountResult.Value is null)
            {
                await RecordFailureAsync(delivery, $"account_lookup_{accountResult.Error}", cancellationToken);
                return;
            }

            if (delivery.Channel == NotificationChannel.Push)
            {
                if (string.IsNullOrWhiteSpace(accountResult.Value.PushContactReference))
                {
                    await RecordTerminalUnavailableAsync(delivery, "push_destination_unavailable", cancellationToken);
                    return;
                }
                resolvedDestination = accountResult.Value.PushContactReference;
            }
            else
            {
                resolvedDestination = accountResult.Value.ProtectedContactReference
                    ?? accountResult.Value.MobileNumber
                    ?? string.Empty;
                if (string.IsNullOrWhiteSpace(resolvedDestination))
                {
                    await RecordTerminalUnavailableAsync(delivery, "sms_destination_unavailable", cancellationToken);
                    return;
                }
            }
        }

        var rendered = JsonSerializer.Deserialize<RenderedNotification>(delivery.TemplateDataJson)
            ?? new RenderedNotification(delivery.TemplateKey, "PayLink notification", delivery.Reference.Value);

        NotificationSendResult sendResult;
        try
        {
            sendResult = await sender.SendAsync(
                delivery.Channel,
                resolvedDestination,
                rendered.Subject,
                rendered.Body,
                cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            await RecordFailureAsync(delivery, ex.GetType().Name, cancellationToken);
            return;
        }

        if (sendResult.Succeeded)
        {
            await coordinator.ExecuteAsync(async (tx, ct) =>
            {
                var current = await repository.GetByIdAsync(delivery.DeliveryId, tx, ct);
                if (current is not null && current.State == DeliveryState.Pending)
                {
                    var updated = current.RecordSuccess(clock.UtcNow);
                    await repository.UpdateDeliveryAndLogAttemptAsync(
                        updated, succeeded: true, sendResult.ProviderReference, tx, ct);
                }
                return TransactionDecision<bool>.Commit(true);
            }, cancellationToken);
            return;
        }

        await RecordFailureAsync(delivery, sendResult.SafeFailureReason, cancellationToken);
    }

    private async Task RecordFailureAsync(
        NotificationDeliveryRecord delivery,
        string? safeReason,
        CancellationToken cancellationToken)
    {
        var updated = await coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var current = await repository.GetByIdAsync(delivery.DeliveryId, tx, ct);
            if (current is null || current.State != DeliveryState.Pending)
            {
                return TransactionDecision<NotificationDeliveryRecord?>.Rollback(current);
            }

            var next = current.RecordFailure(safeReason, clock.UtcNow);
            await repository.UpdateDeliveryAndLogAttemptAsync(next, succeeded: false, null, tx, ct);
            return TransactionDecision<NotificationDeliveryRecord?>.Commit(next);
        }, cancellationToken);

        if (updated is { State: DeliveryState.Pending })
        {
            throw new NotificationDeliveryTransientException(updated.SafeFailureReason ?? "DeliveryFailed");
        }
    }

    private Task RecordTerminalUnavailableAsync(
        NotificationDeliveryRecord delivery,
        string reason,
        CancellationToken cancellationToken) =>
        coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var current = await repository.GetByIdAsync(delivery.DeliveryId, tx, ct);
            if (current is not null && current.State == DeliveryState.Pending)
            {
                var next = current.MarkTerminalUndelivered(reason, clock.UtcNow);
                await repository.UpdateDeliveryAndLogAttemptAsync(next, succeeded: false, null, tx, ct);
            }
            return TransactionDecision<bool>.Commit(true);
        }, cancellationToken);
}
