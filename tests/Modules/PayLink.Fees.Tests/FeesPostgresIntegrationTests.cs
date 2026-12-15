using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Fees.Contracts.Commands;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Contracts.Interfaces;
using PayLink.Fees.Contracts.Queries;
using PayLink.Testing;

namespace PayLink.Fees.Tests;

public sealed class FeesPostgresIntegrationTests
{
    [PostgresFact]
    public async Task FeesAndCommissions_PersistInFeesSchema_WithPromotionsPagingAuditRollbackAndIdempotency()
    {
        await using var db = await PostgresFixture.CreateAsync();
        var failAudit = false;
        var audit = new ContractFake<IAuditApi>();
        audit.Handle(a => a.AppendAdministrativeAsync(default!, default!, default), inv =>
        {
            var record = inv.Argument<AdministrativeAuditRecord>(0);
            return Task.FromResult(failAudit
                ? Result<AuditId>.Failure(ErrorCode.TransientInfrastructureError, record.CorrelationId)
                : Result<AuditId>.Success(new AuditId(Guid.NewGuid()), record.CorrelationId));
        });

        await using var services = db.BuildProvider(audit.Api);
        await db.ApplyMigrationsAsync(services);

        await using var scope = services.CreateAsyncScope();
        var fees = scope.ServiceProvider.GetRequiredService<IFeesApi>();
        var commissions = scope.ServiceProvider.GetRequiredService<ICommissionsApi>();
        var coordinator = scope.ServiceProvider.GetRequiredService<ITransactionCoordinator>();
        var admin = new ActorContext(Guid.NewGuid(), ActorRole.Administrator, "pg-fees-corr");
        var billerId = Guid.NewGuid();
        var service1 = new ServiceKey(billerId, Guid.NewGuid());
        var service2 = new ServiceKey(billerId, Guid.NewGuid());
        var rule1 = Guid.NewGuid();
        var rule2 = Guid.NewGuid();

        Assert.True((await fees.UpsertFeeRuleAsync(
            new UpsertFeeRuleCommand(admin, rule1, service1, new FixedFeeRule(new Money(2.50m)), true, null))).IsSuccess);
        Assert.True((await fees.UpsertFeeRuleAsync(
            new UpsertFeeRuleCommand(admin, rule2, service2, new PercentageFeeRule(0.015m, new Money(1m)), true, null))).IsSuccess);

        // Audit failure rolls back rule & promotion updates
        failAudit = true;
        var rolledBackRule = await fees.UpsertFeeRuleAsync(
            new UpsertFeeRuleCommand(admin, rule1, service1, new FixedFeeRule(new Money(9.00m)), true, 1));
        Assert.False(rolledBackRule.IsSuccess);
        var rolledBackPromo = await fees.SetPromotionAsync(
            new SetPromotionCommand(admin, billerId, new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 3), null));
        Assert.False(rolledBackPromo.IsSuccess);
        failAudit = false;

        // Cursor pagination across 2 rules
        var page1 = await fees.GetFeeRulesAsync(new GetFeeRulesQuery(admin, new PageRequest(1), billerId));
        Assert.True(page1.IsSuccess);
        Assert.Single(page1.Value!.Items);
        Assert.NotNull(page1.Value.NextCursor);
        var page2 = await fees.GetFeeRulesAsync(new GetFeeRulesQuery(admin, new PageRequest(1, page1.Value.NextCursor), billerId));
        Assert.True(page2.IsSuccess);
        Assert.Single(page2.Value!.Items);
        Assert.Null(page2.Value.NextCursor);

        // SetPromotion succeeds -> quote fee becomes 0.00 EGP
        var promo = await fees.SetPromotionAsync(
            new SetPromotionCommand(admin, billerId, new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 3), null));
        Assert.True(promo.IsSuccess);

        var quote = await fees.CalculateQuoteAsync(
            new CalculateQuoteQuery(service1, new Money(100m), db.Clock.UtcNow, true));
        Assert.True(quote.IsSuccess);
        Assert.Equal(0.00m, quote.Value!.Fee.Amount);
        Assert.Equal(0.00m, quote.Value.AgentCommission!.Value.Amount);

        var cmd = new RecordCommissionCommand(
            "pg-pay-001", Guid.NewGuid(), new Money(2.50m), 0.40m, new Money(1.00m), new OperationKey("pg-comm-001"));
        var firstCommission = await coordinator.ExecuteAsync(async (tx, ct) =>
            TransactionDecision<Result<CommissionRecord>>.Commit(await commissions.RecordCommissionAsync(cmd, tx, ct)));
        Assert.True(firstCommission.IsSuccess);

        var replayCommission = await coordinator.ExecuteAsync(async (tx, ct) =>
            TransactionDecision<Result<CommissionRecord>>.Commit(await commissions.RecordCommissionAsync(cmd, tx, ct)));
        Assert.True(replayCommission.IsSuccess);
        Assert.Equal(firstCommission.Value!.CommissionId, replayCommission.Value!.CommissionId);

        var conflictCommission = await coordinator.ExecuteAsync(async (tx, ct) =>
            TransactionDecision<Result<CommissionRecord>>.Commit(await commissions.RecordCommissionAsync(
                cmd with { FeeBase = new Money(5.00m), Amount = new Money(2.00m) }, tx, ct)));
        Assert.Equal(ErrorCode.IdempotencyConflict, conflictCommission.Error);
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
        internal TestClock Clock { get; } = new(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));

        internal static async Task<PostgresFixture> CreateAsync()
        {
            var builder = new NpgsqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable("PAYLINK_TEST_POSTGRES"))
            { Pooling = false };
            var admin = NpgsqlDataSource.Create(builder.ConnectionString);
            var dbName = $"paylink_fees_{Guid.NewGuid():N}";
            await using var create = admin.CreateCommand($"CREATE DATABASE {dbName}");
            await create.ExecuteNonQueryAsync();
            builder.Database = dbName;
            return new PostgresFixture(admin, dbName, builder.ConnectionString);
        }

        internal ServiceProvider BuildProvider(IAuditApi auditApi)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IClock>(Clock);
            services.AddSingleton(auditApi);
            services.AddPayLinkInfrastructure(connectionString, o => { o.ApplyMigrations = true; o.EnableWorkers = false; });
            services.AddFeesModule();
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
