using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Contracts.Events;
using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Notifications.Application;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Notifications.Contracts.Interfaces;
using PayLink.Notifications.Contracts.Queries;
using PayLink.Payments.Contracts.Events;
using PayLink.Testing;

namespace PayLink.Notifications.Tests;

public sealed class NotificationsPostgresIntegrationTests
{
    [Fact]
    public async Task FixtureProvider_ResolvesHostedServiceAndEventRegistry()
    {
        var accounts = new ContractFake<IAccountsApi>();
        var sender = new FailingSmsSender();
        await using var services = PostgresFixture.CreateProvider(
            "Host=127.0.0.1;Database=unused", new TestClock(DateTimeOffset.UtcNow), accounts.Api, sender);
        Assert.NotNull(services.GetRequiredService<IHostedService>());
    }

    [PostgresFact]
    public async Task PaymentOutcomeEvent_EnqueuesAndDeliversViaOutboxInboxAndJobs_AndHandlesHc5Outage()
    {
        await using var db = await PostgresFixture.CreateAsync();
        var sender = new FailingSmsSender();
        var accounts = new ContractFake<IAccountsApi>();
        var payerId = Guid.NewGuid();
        accounts.Respond(a => a.GetAccountAsync(default!, default, default),
            Result<AccountSnapshot>.Success(new AccountSnapshot(
                payerId, ActorRole.Customer, true, VerificationLevel.Basic, true,
                "+201000000001", "push-dest-1", "sms-dest-1", 1), "corr-pg-not"));

        await using var services = db.BuildProvider(accounts.Api, sender);
        var worker = services.GetRequiredService<IHostedService>();
        await worker.StartAsync(CancellationToken.None);

        try
        {
            var health = services.GetRequiredService<HealthCheckService>();
            var readyDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
            while (DateTimeOffset.UtcNow < readyDeadline)
            {
                var report = await health.CheckHealthAsync(r => r.Tags.Contains("ready"));
                if (report.Status == HealthStatus.Healthy)
                {
                    break;
                }
                await Task.Delay(50);
            }

            var readyCheck = await health.CheckHealthAsync(r => r.Tags.Contains("ready"));
            Assert.Equal(HealthStatus.Healthy, readyCheck.Status);

            var coordinator = services.GetRequiredService<ITransactionCoordinator>();
            var publisher = services.GetRequiredService<IEventPublisher>();
            var serviceKey = new ServiceKey(Guid.NewGuid(), Guid.NewGuid());
            var envelope = new EventEnvelope<PaymentOutcomeV1>(
                new EventMetadata(Guid.NewGuid(), nameof(PaymentOutcomeV1), 1, db.Clock.UtcNow, "Payments", "corr-pg-not"),
                new PaymentOutcomeV1("PG-PAY-HC5", 3, serviceKey, "ElectroCo", "Electricity",
                    PaymentTerminalOutcome.Completed, new Money(350m), new Money(2.50m), new Money(352.50m),
                    null, payerId, "sms-dest-1", db.Clock.UtcNow, null));

            await coordinator.ExecuteAsync(async (tx, ct) =>
            {
                await publisher.EnqueueAsync(envelope, tx, ct);
                return TransactionDecision<bool>.Commit(true);
            });

            await using var scope = services.CreateAsyncScope();
            var notifications = scope.ServiceProvider.GetRequiredService<INotificationsApi>();
            var support = new ActorContext(Guid.NewGuid(), ActorRole.Support, "corr-pg-not");
            var query = new GetDeliveryStatusQuery(
                support, new DeliveryReference(DeliveryReferenceKind.Payment, "PG-PAY-HC5"), new PageRequest(10));

            Page<DeliverySnapshot>? latest = null;
            var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
            while (DateTimeOffset.UtcNow < deadline)
            {
                var status = await notifications.GetDeliveryStatusAsync(query);
                if (status.IsSuccess && status.Value is not null && status.Value.Items.Length == 2
                    && status.Value.Items.All(i => i.State != DeliveryState.Pending))
                {
                    latest = status.Value;
                    break;
                }
                await Task.Delay(50);
            }

            Assert.NotNull(latest);
            var sms = Assert.Single(latest!.Items, i => i.Channel == NotificationChannel.Sms);
            var push = Assert.Single(latest.Items, i => i.Channel == NotificationChannel.Push);
            Assert.Equal(DeliveryState.Undelivered, sms.State);
            Assert.Equal(4, sms.AttemptCount);
            Assert.Equal(DeliveryState.Delivered, push.State);
            Assert.Equal(1, push.AttemptCount);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private sealed class FailingSmsSender : INotificationChannelSender
    {
        public Task<NotificationSendResult> SendAsync(
            NotificationChannel channel, string destinationReference, string subject, string body, CancellationToken cancellationToken) =>
            Task.FromResult(channel == NotificationChannel.Sms
                ? new NotificationSendResult(false, "ProviderDown", null)
                : new NotificationSendResult(true, null, "push-ok"));
    }

    private sealed class PostgresFactAttribute : FactAttribute
    {
        public PostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES")))
            {
                Skip = "Set PAYLINK_TEST_POSTGRES to a PostgreSQL 17 connection with CREATEDB permission.";
            }
        }
    }

    private sealed class PostgresFixture(NpgsqlDataSource admin, string dbName, string connectionString) : IAsyncDisposable
    {
        internal IClock Clock { get; } = new SystemClockAdapter();

        internal static async Task<PostgresFixture> CreateAsync()
        {
            var builder = new NpgsqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES"))
            { Pooling = false };
            var admin = NpgsqlDataSource.Create(builder.ConnectionString);
            var dbName = $"paylink_not_{Guid.NewGuid():N}";
            await using var create = admin.CreateCommand($"CREATE DATABASE {dbName}");
            await create.ExecuteNonQueryAsync();
            builder.Database = dbName;
            return new PostgresFixture(admin, dbName, builder.ConnectionString);
        }

        internal ServiceProvider BuildProvider(IAccountsApi accountsApi, INotificationChannelSender sender) =>
            CreateProvider(connectionString, Clock, accountsApi, sender);

        internal static ServiceProvider CreateProvider(
            string connStr, IClock clock, IAccountsApi accountsApi, INotificationChannelSender sender)
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["PayLink:Notifications:SmsMaxRetries"] = "3",
                    ["PayLink:Notifications:RetryDelay"] = "00:00:00.050"
                })
                .Build();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(clock);
            services.AddSingleton(accountsApi);
            services.AddSingleton(sender);
            services.AddPayLinkInfrastructure(connStr, o =>
            {
                o.ApplyMigrations = true;
                o.EnableWorkers = true;
                o.PollInterval = TimeSpan.FromMilliseconds(50);
                o.OutboxRetryDelay = TimeSpan.FromMilliseconds(50);
            });
            services.AddPayLinkEventType<VerificationRequestedV1>(nameof(VerificationRequestedV1), 1);
            services.AddPayLinkEventType<PaymentOutcomeV1>(nameof(PaymentOutcomeV1), 1);
            services.AddNotificationsModule(config);
            return services.BuildServiceProvider(validateScopes: true);
        }

        public async ValueTask DisposeAsync()
        {
            await using var ds = admin;
            await using var drop = ds.CreateCommand($"DROP DATABASE IF EXISTS {dbName} WITH (FORCE)");
            await drop.ExecuteNonQueryAsync();
        }

        private sealed class SystemClockAdapter : IClock
        {
            public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
        }
    }
}
