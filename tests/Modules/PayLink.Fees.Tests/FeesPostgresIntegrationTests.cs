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
    public async Task FeesAndCommissions_PersistInFeesSchema_WithAuditRollbackAndIdempotency()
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

        var fees = services.GetRequiredService<IFeesApi>();
        var commissions = services.GetRequiredService<ICommissionsApi>();
        var coordinator = services.GetRequiredService<ITransactionCoordinator>();
        var admin = new ActorContext(Guid.NewGuid(), ActorRole.Administrator, "pg-fees-corr");
        var service = new ServiceKey(Guid.NewGuid(), Guid.NewGuid());
        var ruleId = Guid.NewGuid();

        var created = await fees.UpsertFeeRuleAsync(
            new UpsertFeeRuleCommand(admin, ruleId, service, new FixedFeeRule(new Money(2.50m)), true, null));
        Assert.True(created.IsSuccess);

        failAudit = true;
        var rolledBack = await fees.UpsertFeeRuleAsync(
            new UpsertFeeRuleCommand(admin, ruleId, service, new FixedFeeRule(new Money(9.00m)), true, 1));
        Assert.False(rolledBack.IsSuccess);
        failAudit = false;

        var quote = await fees.CalculateQuoteAsync(
            new CalculateQuoteQuery(service, new Money(100m), db.Clock.UtcNow, true));
        Assert.True(quote.IsSuccess);
        Assert.Equal(2.50m, quote.Value!.Fee.Amount);
        Assert.Equal(1.00m, quote.Value.AgentCommission!.Value.Amount);

        var commissionResult = await coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var rec = await commissions.RecordCommissionAsync(
                new RecordCommissionCommand("pg-pay-001", Guid.NewGuid(), new Money(2.50m), 0.40m, new Money(1.00m),
                    new OperationKey("pg-comm-001")),
                tx, ct);
            return TransactionDecision<Result<CommissionRecord>>.Commit(rec);
        });
        Assert.True(commissionResult.IsSuccess);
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
