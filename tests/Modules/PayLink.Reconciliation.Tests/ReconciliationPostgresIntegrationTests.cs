using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Contracts.Interfaces;
using PayLink.Payments.Contracts.Queries;
using PayLink.Reconciliation.Contracts;
using PayLink.Reconciliation.Contracts.Commands;
using PayLink.Reconciliation.Contracts.DTOs;
using PayLink.Reconciliation.Contracts.Interfaces;
using PayLink.Reconciliation.Contracts.Queries;
using PayLink.Testing;

namespace PayLink.Reconciliation.Tests;

public sealed class ReconciliationPostgresIntegrationTests
{
    [PostgresFact]
    public async Task ComparisonAndReview_PersistInReconciliationSchema_WithAuditRollback()
    {
        await using var db = await PostgresFixture.CreateAsync();
        var billerId = Guid.NewGuid();
        var service = new ServiceKey(billerId, Guid.NewGuid());
        var importId = Guid.NewGuid();
        var cairoDay = new DateOnly(2026, 12, 15);
        var cutoff = db.Clock.UtcNow;

        var integration = new ContractFake<IBillerIntegrationApi>();
        integration.Respond(i => i.GetSettlementAsync(default!, default),
            Result<SettlementPage>.Success(new SettlementPage(
                new SettlementImportResult(importId, billerId, cairoDay, "chk", true, true, cutoff, 1),
                new Page<SettlementRow>([new SettlementRow("PG-HC7", new Money(200m), BillerOutcome.Confirmed, cutoff, "r1")],
                    new PageRequest(200), null)), "corr-int"));

        var payments = new ContractFake<IPaymentsApi>();
        payments.Respond(p => p.ListSettlementPaymentsAsync(default!, default),
            Result<Page<SettlementPaymentView>>.Success(new Page<SettlementPaymentView>(
                [new SettlementPaymentView("PG-HC7", service, new Money(200m), PaymentStatus.Failed, cutoff.AddHours(-1), cutoff.AddHours(-1), cutoff.AddHours(-1), 3)],
                new PageRequest(200), null), "corr-pay"));

        var audit = new ContractFake<IAuditApi>();
        audit.Handle(a => a.AppendAdministrativeAsync(default!, default!, default), inv =>
        {
            var rec = inv.Argument<AdministrativeAuditRecord>(0);
            return Task.FromResult(Result<AuditId>.Success(new AuditId(Guid.NewGuid()), rec.CorrelationId));
        });

        await using var services = db.BuildProvider(integration.Api, payments.Api, audit.Api);
        await db.ApplyMigrationsAsync(services);

        var comparison = services.GetRequiredService<IReconciliationComparison>();
        var api = services.GetRequiredService<IReconciliationApi>();
        var support = new ActorContext(Guid.NewGuid(), ActorRole.Support, "corr-pg-rec");

        var run = await comparison.RunComparisonAsync(new RunComparisonCommand(importId, cutoff, "corr-pg-rec"));
        Assert.True(run.IsSuccess);
        Assert.Equal(1, run.Value!.DiscrepancyCount);

        var report = await api.GetReportAsync(new GetReportQuery(support, run.Value.RunId, new PageRequest(10)));
        Assert.True(report.IsSuccess);
        var discrepancy = Assert.Single(report.Value!.Discrepancies.Items);
        Assert.Equal(DiscrepancyType.OutcomeMismatch, discrepancy.Type);

        var reviewed = await api.MarkReviewedAsync(new MarkReviewedCommand(support, discrepancy.DiscrepancyId, "Confirmed HC7"));
        Assert.True(reviewed.IsSuccess);
        Assert.Equal(DiscrepancyReviewState.Reviewed, reviewed.Value!.ReviewState);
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
        internal TestClock Clock { get; } = new(new DateTimeOffset(2026, 12, 15, 22, 0, 0, TimeSpan.Zero));

        internal static async Task<PostgresFixture> CreateAsync()
        {
            var builder = new NpgsqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES"))
            { Pooling = false };
            var admin = NpgsqlDataSource.Create(builder.ConnectionString);
            var dbName = $"paylink_rec_{Guid.NewGuid():N}";
            await using var create = admin.CreateCommand($"CREATE DATABASE {dbName}");
            await create.ExecuteNonQueryAsync();
            builder.Database = dbName;
            return new PostgresFixture(admin, dbName, builder.ConnectionString);
        }

        internal ServiceProvider BuildProvider(IBillerIntegrationApi integrationApi, IPaymentsApi paymentsApi, IAuditApi auditApi)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IClock>(Clock);
            services.AddSingleton(integrationApi);
            services.AddSingleton(paymentsApi);
            services.AddSingleton(auditApi);
            services.AddPayLinkInfrastructure(connectionString, o => { o.ApplyMigrations = true; o.EnableWorkers = false; });
            services.AddReconciliationModule();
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
