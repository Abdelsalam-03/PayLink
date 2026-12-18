using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.BuildingBlocks.Infrastructure.Persistence;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Testing;

namespace PayLink.Catalog.Tests;

internal sealed class CatalogPostgresFactAttribute : FactAttribute
{
    internal const string ConnectionVariable = "PAYLINK_TEST_POSTGRES";

    public CatalogPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
        {
            Skip = $"Set {ConnectionVariable} to a PostgreSQL 17 connection with CREATEDB permission.";
        }
    }
}

internal sealed class CatalogPostgresFixture(
    NpgsqlDataSource admin, string databaseName, ServiceProvider services, CatalogPostgresFixture.AuditProbe probe)
    : IAsyncDisposable
{
    private const string AuditTable = "test_catalog.audit_entries";

    internal AuditProbe Audit { get; } = probe;

    internal AsyncServiceScope CreateScope() => services.CreateAsyncScope();

    internal static ServiceCollection RegisterCatalog(string? connectionString)
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IActorContext>(new CatalogTestActor());
        collection.AddPayLinkInfrastructure(connectionString, options =>
        {
            options.EnableWorkers = false;
            options.ApplyMigrations = connectionString is not null;
        });
        collection.AddCatalogModule();
        return collection;
    }

    internal static async Task<CatalogPostgresFixture> CreateAsync(bool integrationRegistered = true)
    {
        var settings = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(CatalogPostgresFactAttribute.ConnectionVariable))
        {
            Pooling = false
        };
        var admin = NpgsqlDataSource.Create(settings.ConnectionString);
        var databaseName = $"paylink_catalog_test_{Guid.NewGuid():N}";
        var created = false;
        ServiceProvider? provider = null;
        try
        {
            await using var create = admin.CreateCommand($"CREATE DATABASE {databaseName}");
            await create.ExecuteNonQueryAsync();
            created = true;
            settings.Database = databaseName;

            var collection = RegisterCatalog(settings.ConnectionString);
            collection.AddPayLinkMigration("test_catalog", 1, $"""
                CREATE SCHEMA test_catalog;
                CREATE TABLE {AuditTable} (id uuid PRIMARY KEY);
                """);
            var audit = new ContractFake<IAuditApi>();
            var integration = new ContractFake<IBillerIntegrationApi>();
            integration.Respond(api => api.GetCapabilitiesAsync(default!, default),
                Result<IntegrationCapabilities>.Success(
                    new IntegrationCapabilities(integrationRegistered, integrationRegistered, integrationRegistered,
                        BillerCallbackMode.None), "catalog-test"));
            collection.AddSingleton(audit.Api);
            collection.AddSingleton(integration.Api);
            provider = collection.BuildServiceProvider(validateScopes: true);

            var probe = new AuditProbe();
            var commands = provider.GetRequiredService<PostgresCommandFactory>();
            audit.Handle(api => api.AppendAdministrativeAsync(default!, default!, default), async invocation =>
            {
                var record = invocation.Argument<AdministrativeAuditRecord>(0);
                var transaction = invocation.Argument<ITransactionContext>(1);
                var cancellationToken = invocation.Argument<CancellationToken>(2);
                var id = Guid.NewGuid();
                await using var command = commands.CreateCommand($"INSERT INTO {AuditTable} VALUES (@id)", transaction);
                command.Parameters.AddWithValue("id", id);
                await command.ExecuteNonQueryAsync(cancellationToken);
                return probe.RejectWrites
                    ? Result<AuditId>.Failure(ErrorCode.TransientInfrastructureError, record.CorrelationId)
                    : Result<AuditId>.Success(new AuditId(id), record.CorrelationId);
            });

            await ApplyMigrationsAsync(provider);
            return new CatalogPostgresFixture(admin, databaseName, provider, probe);
        }
        catch
        {
            await using var dataSource = admin;
            if (provider is not null)
            {
                await provider.DisposeAsync();
            }

            if (created)
            {
                await DropDatabaseAsync(dataSource, databaseName);
            }

            throw;
        }
    }

    internal Task<long> CountAuditRowsAsync() => services.GetRequiredService<ITransactionCoordinator>()
        .ExecuteAsync(async (transaction, cancellationToken) =>
        {
            var commands = services.GetRequiredService<PostgresCommandFactory>();
            await using var query = commands.CreateCommand($"SELECT COUNT(*) FROM {AuditTable}", transaction);
            var count = (long)(await query.ExecuteScalarAsync(cancellationToken))!;
            return TransactionDecision<long>.Commit(count);
        });

    public async ValueTask DisposeAsync()
    {
        await using var dataSource = admin;
        try
        {
            await services.DisposeAsync();
        }
        finally
        {
            await DropDatabaseAsync(dataSource, databaseName);
        }
    }

    private static async Task ApplyMigrationsAsync(ServiceProvider provider)
    {
        // Use the same hosted migration entry point as PayLink with queue workers disabled.
        var worker = Assert.Single(provider.GetServices<IHostedService>().OfType<BackgroundService>());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await worker.StartAsync(timeout.Token);
        try
        {
            await worker.ExecuteTask!.WaitAsync(timeout.Token);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private static async Task DropDatabaseAsync(NpgsqlDataSource admin, string databaseName)
    {
        await using var drop = admin.CreateCommand($"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE)");
        await drop.ExecuteNonQueryAsync();
    }

    internal sealed class AuditProbe
    {
        internal bool RejectWrites { get; set; }
    }

    private sealed class CatalogTestActor : IActorContext
    {
        public ActorContext Current { get; } = new(Guid.NewGuid(), ActorRole.Customer, "catalog-query-test");
    }
}
