using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Contracts.Events;
using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Notifications.Application;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Notifications.Contracts.Queries;
using PayLink.Notifications.Domain;
using PayLink.Payments.Contracts.Events;
using PayLink.Testing;

namespace PayLink.Notifications.Tests;

public sealed class NotificationsApplicationTests
{
    private static readonly ServiceKey ElectricityService = new(
        Guid.Parse("20000000-0000-0000-0000-000000000001"),
        Guid.Parse("20000000-0000-0000-0000-000000000002"));

    [Fact]
    public async Task HC5_SmsProviderDown_RetriesThreeTimesThenMarksUndelivered_WhilePushSucceeds()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
        var repo = new InMemoryNotificationRepository();
        var scheduler = new InMemoryJobScheduler();
        var tx = new FakeTransactionCoordinator();
        var options = new NotificationOptions();
        var payerId = Guid.NewGuid();

        var accounts = new ContractFake<IAccountsApi>();
        accounts.Respond(a => a.GetAccountAsync(default!, default, default),
            Result<AccountSnapshot>.Success(new AccountSnapshot(
                payerId, ActorRole.Customer, true, VerificationLevel.Basic, true,
                "+201000000001", "push-token-01", "contact-01", 1), "corr-hc5"));

        var sender = new StubNotificationChannelSender((channel, _, _, _, _) =>
            channel == NotificationChannel.Sms
                ? Task.FromResult(new NotificationSendResult(false, "SMS gateway 503", null))
                : Task.FromResult(new NotificationSendResult(true, null, "push-msg-1")));

        var outcomeHandler = new PaymentOutcomeNotificationHandler(repo, scheduler, options, clock);
        var jobHandler = new NotificationDeliveryJobHandler(repo, sender, tx, clock, accounts.Api);

        var envelope = new EventEnvelope<PaymentOutcomeV1>(
            new EventMetadata(Guid.NewGuid(), nameof(PaymentOutcomeV1), 1, clock.UtcNow, "Payments", "corr-hc5", AggregateReference: "PAY-HC5"),
            new PaymentOutcomeV1("PAY-HC5", 3, ElectricityService, "ElectroCo", "Electricity",
                PaymentTerminalOutcome.Completed, new Money(350m), new Money(2.50m), new Money(352.50m),
                null, payerId, "protected-sms-ref", clock.UtcNow, null));

        await outcomeHandler.HandleAsync(envelope, new FakeTransactionContext());

        // 2 jobs scheduled: SMS + Push
        Assert.Equal(2, scheduler.Jobs.Count);
        var smsJob = scheduler.Jobs.Single(j => repo.GetById(j.Payload.DeliveryId).Channel == NotificationChannel.Sms);
        var pushJob = scheduler.Jobs.Single(j => repo.GetById(j.Payload.DeliveryId).Channel == NotificationChannel.Push);
        Assert.Equal(4, smsJob.MaxAttempts);

        // Push succeeds on first attempt
        await jobHandler.HandleAsync(pushJob);
        Assert.Equal(DeliveryState.Delivered, repo.GetById(pushJob.Payload.DeliveryId).State);

        // SMS fails attempts 1, 2, 3 (throws transient exception so DurableQueue reschedules)
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await Assert.ThrowsAsync<NotificationDeliveryTransientException>(() => jobHandler.HandleAsync(smsJob));
            var state = repo.GetById(smsJob.Payload.DeliveryId);
            Assert.Equal(DeliveryState.Pending, state.State);
            Assert.Equal(attempt, state.AttemptCount);
        }

        // 4th attempt exhausts retries -> marks Undelivered and returns cleanly (no further retries)
        await jobHandler.HandleAsync(smsJob);
        var finalSms = repo.GetById(smsJob.Payload.DeliveryId);
        Assert.Equal(DeliveryState.Undelivered, finalSms.State);
        Assert.Equal(4, finalSms.AttemptCount);
        Assert.Equal("SMS gateway 503", finalSms.SafeFailureReason);
        Assert.Equal(4, repo.GetAttemptCount(finalSms.DeliveryId));
    }

    [Fact]
    public async Task HC5_SmsSenderThrowsException_RetriesThreeTimesThenMarksUndelivered()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
        var repo = new InMemoryNotificationRepository();
        var scheduler = new InMemoryJobScheduler();
        var tx = new FakeTransactionCoordinator();
        var options = new NotificationOptions();
        var payerId = Guid.NewGuid();

        var sender = new StubNotificationChannelSender((channel, _, _, _, _) =>
            channel == NotificationChannel.Sms
                ? Task.FromException<NotificationSendResult>(new HttpRequestException("connection refused"))
                : Task.FromResult(new NotificationSendResult(true, null, "push-ok")));

        var outcomeHandler = new PaymentOutcomeNotificationHandler(repo, scheduler, options, clock);
        var jobHandler = new NotificationDeliveryJobHandler(repo, sender, tx, clock);

        var envelope = new EventEnvelope<PaymentOutcomeV1>(
            new EventMetadata(Guid.NewGuid(), nameof(PaymentOutcomeV1), 1, clock.UtcNow, "Payments", "corr-ex"),
            new PaymentOutcomeV1("PAY-EX", 3, ElectricityService, "ElectroCo", "Electricity",
                PaymentTerminalOutcome.Completed, new Money(350m), new Money(2.50m), new Money(352.50m),
                null, payerId, "protected-sms-ref", clock.UtcNow, null));

        await outcomeHandler.HandleAsync(envelope, new FakeTransactionContext());
        var smsJob = scheduler.Jobs.Single(j => repo.GetById(j.Payload.DeliveryId).Channel == NotificationChannel.Sms);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await Assert.ThrowsAsync<NotificationDeliveryTransientException>(() => jobHandler.HandleAsync(smsJob));
            Assert.Equal(attempt, repo.GetById(smsJob.Payload.DeliveryId).AttemptCount);
        }

        await jobHandler.HandleAsync(smsJob);
        var finalSms = repo.GetById(smsJob.Payload.DeliveryId);
        Assert.Equal(DeliveryState.Undelivered, finalSms.State);
        Assert.Equal(4, finalSms.AttemptCount);
        Assert.Equal("HttpRequestException", finalSms.SafeFailureReason);
    }

    [Fact]
    public async Task SmsRetry_SucceedsOnSecondAttempt_AndDuplicateOutcomeCreatesNoDuplicateDeliveries()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
        var repo = new InMemoryNotificationRepository();
        var scheduler = new InMemoryJobScheduler();
        var tx = new FakeTransactionCoordinator();
        var options = new NotificationOptions();
        var payerId = Guid.NewGuid();

        var accounts = new ContractFake<IAccountsApi>();
        accounts.Respond(a => a.GetAccountAsync(default!, default, default),
            Result<AccountSnapshot>.Success(new AccountSnapshot(
                payerId, ActorRole.Customer, true, VerificationLevel.Basic, true,
                "+201000000001", null, "contact-01", 1), "corr-retry"));

        var smsAttempts = 0;
        var sender = new StubNotificationChannelSender((channel, _, _, _, _) =>
        {
            if (channel == NotificationChannel.Sms && ++smsAttempts == 1)
            {
                return Task.FromResult(new NotificationSendResult(false, "temporary timeout", null));
            }
            return Task.FromResult(new NotificationSendResult(true, null, "ok"));
        });

        var outcomeHandler = new PaymentOutcomeNotificationHandler(repo, scheduler, options, clock);
        var jobHandler = new NotificationDeliveryJobHandler(repo, sender, tx, clock, accounts.Api);

        var envelope = new EventEnvelope<PaymentOutcomeV1>(
            new EventMetadata(Guid.NewGuid(), nameof(PaymentOutcomeV1), 1, clock.UtcNow, "Payments", "corr-retry"),
            new PaymentOutcomeV1("PAY-OK2", 3, ElectricityService, "ElectroCo", "Electricity",
                PaymentTerminalOutcome.Completed, new Money(100m), new Money(2.50m), new Money(102.50m),
                null, payerId, "protected-sms-ref", clock.UtcNow, null));

        await outcomeHandler.HandleAsync(envelope, new FakeTransactionContext());
        await outcomeHandler.HandleAsync(envelope, new FakeTransactionContext()); // Duplicate delivery of same event

        Assert.Equal(2, repo.Count); // 1 SMS + 1 Push only

        var smsJob = scheduler.Jobs.Single(j => repo.GetById(j.Payload.DeliveryId).Channel == NotificationChannel.Sms);
        await Assert.ThrowsAsync<NotificationDeliveryTransientException>(() => jobHandler.HandleAsync(smsJob));
        await jobHandler.HandleAsync(smsJob);

        var smsState = repo.GetById(smsJob.Payload.DeliveryId);
        Assert.Equal(DeliveryState.Delivered, smsState.State);
        Assert.Equal(2, smsState.AttemptCount);
        Assert.Null(smsState.SafeFailureReason);

        // Push with no push contact ref -> Undelivered without throwing for retry
        var pushJob = scheduler.Jobs.Single(j => repo.GetById(j.Payload.DeliveryId).Channel == NotificationChannel.Push);
        await jobHandler.HandleAsync(pushJob);
        Assert.Equal(DeliveryState.Undelivered, repo.GetById(pushJob.Payload.DeliveryId).State);
    }

    [Fact]
    public async Task VerificationRequested_AndSupportDeliveryStatusQuery_EnforceProtectedRefAndAuth()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
        var repo = new InMemoryNotificationRepository();
        var scheduler = new InMemoryJobScheduler();
        var tx = new FakeTransactionCoordinator();
        var options = new NotificationOptions();

        var service = new NotificationsService(repo, scheduler, tx, options, clock);
        var verificationHandler = new VerificationRequestedHandler(service);

        var reqId = Guid.NewGuid();
        var evt = new EventEnvelope<VerificationRequestedV1>(
            new EventMetadata(Guid.NewGuid(), nameof(VerificationRequestedV1), 1, clock.UtcNow, "AccountsWallet", "corr-ver"),
            new VerificationRequestedV1(reqId, "recipient-ref", "protected-otp-ref"));

        await verificationHandler.HandleAsync(evt, new FakeTransactionContext());
        Assert.Single(scheduler.Jobs);

        var reference = new DeliveryReference(DeliveryReferenceKind.Verification, reqId.ToString("D"));
        var anon = await service.GetDeliveryStatusAsync(new GetDeliveryStatusQuery(
            new ActorContext(null, ActorRole.Anonymous, "c1"), reference, new PageRequest(10)));
        Assert.Equal(ErrorCode.Unauthenticated, anon.Error);

        var cust = await service.GetDeliveryStatusAsync(new GetDeliveryStatusQuery(
            new ActorContext(Guid.NewGuid(), ActorRole.Customer, "c2"), reference, new PageRequest(10)));
        Assert.Equal(ErrorCode.Forbidden, cust.Error);

        var support = await service.GetDeliveryStatusAsync(new GetDeliveryStatusQuery(
            new ActorContext(Guid.NewGuid(), ActorRole.Support, "c3"), reference, new PageRequest(10)));
        Assert.True(support.IsSuccess);
        var item = Assert.Single(support.Value!.Items);
        Assert.Equal(DeliveryState.Pending, item.State);
        Assert.Equal(NotificationChannel.Sms, item.Channel);
    }

    private sealed class FakeTransactionContext : ITransactionContext;

    private sealed class FakeTransactionCoordinator : ITransactionCoordinator
    {
        public async Task<T> ExecuteAsync<T>(
            Func<ITransactionContext, CancellationToken, Task<TransactionDecision<T>>> work,
            CancellationToken cancellationToken = default)
        {
            var decision = await work(new FakeTransactionContext(), cancellationToken);
            return decision.Value;
        }
    }

    private sealed class InMemoryJobScheduler : IJobScheduler
    {
        public List<ScheduledJob<NotificationDeliveryJobPayload>> Jobs { get; } = [];

        public Task<bool> ScheduleAsync<T>(
            ScheduledJob<T> job, ITransactionContext transaction, CancellationToken cancellationToken = default)
        {
            if (job is ScheduledJob<NotificationDeliveryJobPayload> typed && Jobs.All(j => j.JobKey != typed.JobKey))
            {
                Jobs.Add(typed);
                return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }

        public Task<bool> CancelAsync(string jobKey, ITransactionContext transaction, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class StubNotificationChannelSender(
        Func<NotificationChannel, string, string, string, CancellationToken, Task<NotificationSendResult>> send)
        : INotificationChannelSender
    {
        public Task<NotificationSendResult> SendAsync(
            NotificationChannel channel, string destinationReference, string subject, string body, CancellationToken cancellationToken) =>
            send(channel, destinationReference, subject, body, cancellationToken);
    }

    private sealed class InMemoryNotificationRepository : INotificationRepository
    {
        private readonly Dictionary<Guid, NotificationDeliveryRecord> byId = [];
        private readonly Dictionary<(DeliveryReferenceKind, string, NotificationChannel, string), Guid> dedupe = [];
        private readonly Dictionary<Guid, int> attempts = [];

        public int Count => byId.Count;
        public NotificationDeliveryRecord GetById(Guid id) => byId[id];
        public int GetAttemptCount(Guid id) => attempts.GetValueOrDefault(id);

        public Task<NotificationDeliveryRecord?> TryCreateDeliveryAsync(
            NotificationDeliveryRecord delivery, ITransactionContext tx, CancellationToken ct)
        {
            var key = (delivery.Reference.Kind, delivery.Reference.Value, delivery.Channel, delivery.DestinationReference);
            if (dedupe.ContainsKey(key))
            {
                return Task.FromResult<NotificationDeliveryRecord?>(null);
            }

            dedupe[key] = delivery.DeliveryId;
            byId[delivery.DeliveryId] = delivery;
            return Task.FromResult<NotificationDeliveryRecord?>(delivery);
        }

        public Task<NotificationDeliveryRecord?> GetByIdAsync(Guid deliveryId, ITransactionContext tx, CancellationToken ct) =>
            Task.FromResult(byId.GetValueOrDefault(deliveryId));

        public Task UpdateDeliveryAndLogAttemptAsync(
            NotificationDeliveryRecord updated, bool succeeded, string? providerReference, ITransactionContext tx, CancellationToken ct)
        {
            byId[updated.DeliveryId] = updated;
            attempts[updated.DeliveryId] = attempts.GetValueOrDefault(updated.DeliveryId) + 1;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<NotificationDeliveryRecord>> ListByReferenceAsync(
            DeliveryReference reference, Guid? afterDeliveryId, int limit, ITransactionContext tx, CancellationToken ct)
        {
            var list = byId.Values
                .Where(d => d.Reference == reference && (!afterDeliveryId.HasValue || d.DeliveryId.CompareTo(afterDeliveryId.Value) > 0))
                .OrderBy(d => d.DeliveryId)
                .Take(limit)
                .ToArray();
            return Task.FromResult<IReadOnlyList<NotificationDeliveryRecord>>(list);
        }
    }
}
