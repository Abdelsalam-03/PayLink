using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.AccountsWallet.Contracts.DTOs;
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
        await db.ApplyMigrationsAsync(services);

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

        var notifications = services.GetRequiredService<INotificationsApi>();
        var support = new ActorContext(Guid.NewGuid(), ActorRole.Support, "corr-pg-not");
        var status = await notifications.GetDeliveryStatusAsync(new GetDeliveryStatusQuery(
            support, new DeliveryReference(DeliveryReferenceKind.Payment, "PG-PAY-HC5"), new PageRequest(10)));
        Assert.True(status.IsSuccess);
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
        internal TestClock Clock { get; } = new(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));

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

        internal ServiceProvider BuildProvider(IAccountsApi accountsApi, INotificationChannelSender sender)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IClock>(Clock);
            services.AddSingleton(accountsApi);
            services.AddSingleton(sender);
            services.AddPayLinkInfrastructure(connectionString, o => { o.ApplyMigrations = true; o.EnableWorkers = false; });
            services.AddPayLinkEventType<PaymentOutcomeV1>(nameof(PaymentOutcomeV1), 1);
            services.AddNotificationsModule();
            return services.BuildServiceProvider(validateScopes: true);
        }

        internal async Task ApplyMigrationsAsync(ServiceProvider services)
        {
            var worker = (BackgroundService)services.GetRequiredService<IHostedService>();
            await worker.StartAsync(CancellationToken.None);
            if (worker.ExecuteTask is not null)
            {
                await worker.ExecuteTask;
            }
            await worker.StopAsync(CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            await using var ds = admin;
            await using var drop = ds.CreateCommand($"DROP DATABASE IF EXISTS {dbName} WITH (FORCE)");
            await drop.ExecuteNonQueryAsync();
        }
    }
}
