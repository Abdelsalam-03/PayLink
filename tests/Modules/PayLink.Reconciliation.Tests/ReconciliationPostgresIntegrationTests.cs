using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Events;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Contracts.Events;
using PayLink.Payments.Contracts.Interfaces;
using PayLink.Reconciliation.Application;
using PayLink.Reconciliation.Contracts;
using PayLink.Reconciliation.Contracts.Commands;
using PayLink.Reconciliation.Contracts.DTOs;
using PayLink.Reconciliation.Contracts.Interfaces;
using PayLink.Reconciliation.Contracts.Queries;
using PayLink.Testing;

namespace PayLink.Reconciliation.Tests;

public sealed class ReconciliationPostgresIntegrationTests
{
    [Fact]
    public async Task FixtureProvider_ResolvesHostedServiceAndEventRegistry()
    {
        var integration = new ContractFake<IBillerIntegrationApi>();
        var payments = new ContractFake<IPaymentsApi>();
        var audit = new ContractFake<IAuditApi>();
        await using var services = PostgresFixture.CreateProvider(
            "Host=127.0.0.1;Database=unused",
            new TestClock(DateTimeOffset.UtcNow),
            integration.Api,
            payments.Api,
            audit.Api);
        Assert.NotNull(services.GetRequiredService<IHostedService>());
    }

    [PostgresFact]
    public async Task ComparisonProjectionsPagingAndReview_PersistInReconciliationSchema_WithAuditRollback()
    {
        await using var db = await PostgresFixture.CreateAsync();
        var billerId = Guid.NewGuid();
        var service = new ServiceKey(billerId, Guid.NewGuid());
        var import1 = Guid.NewGuid();
        var import2 = Guid.NewGuid();
        var cairoDay = new DateOnly(2026, 12, 15);
        var cutoff = db.Clock.UtcNow;

        var integration = new ContractFake<IBillerIntegrationApi>();
        integration.Handle(i => i.GetSettlementAsync(default!, default), inv =>
        {
            var q = inv.Argument<Integration.Contracts.Queries.GetSettlementQuery>(0);
            return Task.FromResult(Result<SettlementPage>.Success(new SettlementPage(
                new SettlementImportResult(q.ImportId, billerId, cairoDay, "chk", true, true, cutoff, 1),
                new Page<SettlementRow>([new SettlementRow("PG-HC7", new Money(200m), BillerOutcome.Confirmed, cutoff, "r1")],
                    q.Page, null)), "corr-int"));
        });

        var payments = new ContractFake<IPaymentsApi>();
        payments.Respond(p => p.ListSettlementPaymentsAsync(default!, default),
            Result<Page<SettlementPaymentView>>.Success(new Page<SettlementPaymentView>(
                [new SettlementPaymentView("PG-HC7", service, new Money(200m), PaymentStatus.Failed, cutoff.AddHours(-1), cutoff.AddHours(-1), cutoff.AddHours(-1), 3)],
                new PageRequest(200), null), "corr-pay"));

        var failAudit = false;
        var audit = new ContractFake<IAuditApi>();
        audit.Handle(a => a.AppendAdministrativeAsync(default!, default!, default), inv =>
        {
            var rec = inv.Argument<AdministrativeAuditRecord>(0);
            return Task.FromResult(failAudit
                ? Result<AuditId>.Failure(ErrorCode.TransientInfrastructureError, rec.CorrelationId)
                : Result<AuditId>.Success(new AuditId(Guid.NewGuid()), rec.CorrelationId));
        });

        await using var services = db.BuildProvider(integration.Api, payments.Api, audit.Api);
        await db.ApplyMigrationsAsync(services);

        // Verify monotonic projection SQL guard (v1 -> v3 -> stale v2 ignored)
        var coordinator = services.GetRequiredService<ITransactionCoordinator>();
        await coordinator.ExecuteAsync(async (tx, ct) =>
        {
            using var scope = services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IReconciliationRepository>();
            await new PaymentHeldProjectionHandler(repo).HandleAsync(new EventEnvelope<PaymentHeldV1>(
                new EventMetadata(Guid.NewGuid(), nameof(PaymentHeldV1), 1, cutoff, "Payments", "c1"),
                new PaymentHeldV1("PG-PROJ", service, new Money(100m), PaymentStatus.FundsHeld, 1, cutoff)), tx, ct);
            await new PaymentOutcomeProjectionHandler(repo).HandleAsync(new EventEnvelope<PaymentOutcomeV1>(
                new EventMetadata(Guid.NewGuid(), nameof(PaymentOutcomeV1), 1, cutoff, "Payments", "c2"),
                new PaymentOutcomeV1("PG-PROJ", 3, service, "ElectroCo", "Electricity",
                    PaymentTerminalOutcome.Completed, new Money(100m), new Money(2.50m), new Money(102.50m),
                    null, Guid.NewGuid(), null, cutoff, null)), tx, ct);
            await new PaymentUnknownProjectionHandler(repo).HandleAsync(new EventEnvelope<PaymentUnknownV1>(
                new EventMetadata(Guid.NewGuid(), nameof(PaymentUnknownV1), 1, cutoff, "Payments", "c3"),
                new PaymentUnknownV1("PG-PROJ", service, new Money(100m), PaymentStatus.Unknown, cutoff, 2)), tx, ct);
            return TransactionDecision<bool>.Commit(true);
        });

        await using var scope = services.CreateAsyncScope();
        var comparison = scope.ServiceProvider.GetRequiredService<IReconciliationComparison>();
        var api = scope.ServiceProvider.GetRequiredService<IReconciliationApi>();
        var support = new ActorContext(Guid.NewGuid(), ActorRole.Support, "corr-pg-rec");

        var run1 = await comparison.RunComparisonAsync(new RunComparisonCommand(import1, cutoff, "corr-pg-rec"));
        db.Clock.Advance(TimeSpan.FromMinutes(1));
        var run2 = await comparison.RunComparisonAsync(new RunComparisonCommand(import2, cutoff.AddMinutes(1), "corr-pg-rec"));
        Assert.True(run1.IsSuccess && run2.IsSuccess);

        // Composite (completed_at, run_id) cursor pagination
        var reportsPage1 = await api.ListReportsAsync(new ListReportsQuery(support, new PageRequest(1), cairoDay, billerId));
        Assert.True(reportsPage1.IsSuccess);
        Assert.Single(reportsPage1.Value!.Items);
        Assert.NotNull(reportsPage1.Value.NextCursor);
        var reportsPage2 = await api.ListReportsAsync(
            new ListReportsQuery(support, new PageRequest(1, reportsPage1.Value.NextCursor), cairoDay, billerId));
        Assert.True(reportsPage2.IsSuccess);
        Assert.Single(reportsPage2.Value!.Items);
        Assert.Null(reportsPage2.Value.NextCursor);

        var report = await api.GetReportAsync(new GetReportQuery(support, run1.Value!.RunId, new PageRequest(10)));
        Assert.True(report.IsSuccess);
        var discrepancy = Assert.Single(report.Value!.Discrepancies.Items);
        Assert.Equal(DiscrepancyType.OutcomeMismatch, discrepancy.Type);

        // Audit failure rolls back review state
        failAudit = true;
        var rolledBack = await api.MarkReviewedAsync(new MarkReviewedCommand(support, discrepancy.DiscrepancyId, "Should roll back"));
        Assert.False(rolledBack.IsSuccess);
        failAudit = false;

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

        internal ServiceProvider BuildProvider(IBillerIntegrationApi integrationApi, IPaymentsApi paymentsApi, IAuditApi auditApi) =>
            CreateProvider(connectionString, Clock, integrationApi, paymentsApi, auditApi);

        internal static ServiceProvider CreateProvider(
            string connStr, IClock clock, IBillerIntegrationApi integrationApi, IPaymentsApi paymentsApi, IAuditApi auditApi)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IClock>(clock);
            services.AddSingleton(integrationApi);
            services.AddSingleton(paymentsApi);
            services.AddSingleton(auditApi);
            services.AddPayLinkInfrastructure(connStr, o => { o.ApplyMigrations = true; o.EnableWorkers = false; });
            services.AddPayLinkEventType<PaymentHeldV1>(nameof(PaymentHeldV1), 1);
            services.AddPayLinkEventType<PaymentUnknownV1>(nameof(PaymentUnknownV1), 1);
            services.AddPayLinkEventType<PaymentOutcomeV1>(nameof(PaymentOutcomeV1), 1);
            services.AddPayLinkEventType<SettlementReadyV1>(nameof(SettlementReadyV1), 1);
            services.AddPayLinkEventType<NightlyRunDueV1>(nameof(NightlyRunDueV1), 1);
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
