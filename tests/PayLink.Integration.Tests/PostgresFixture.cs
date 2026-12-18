using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PayLink.AccountsWallet;
using PayLink.Audit;
using PayLink.BuildingBlocks.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.BuildingBlocks.Infrastructure.Persistence;

namespace PayLink.Integration.Tests;

internal sealed class PostgresFactAttribute : FactAttribute
{
    internal const string ConnectionVariable = "PAYLINK_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
        {
            Skip = $"Set {ConnectionVariable} to a PostgreSQL 17 connection with CREATEDB permission.";
        }
    }
}

internal sealed class PostgresFixture : IAsyncDisposable
{
    private readonly NpgsqlDataSource admin;
    private readonly string name;

    internal PostgresFixture(NpgsqlDataSource admin, string name, string connectionString)
    {
        this.admin = admin;
        this.name = name;
        ConnectionString = connectionString;
    }

    internal FakeClock Clock { get; } = new();
    internal TestProbe Probe { get; } = new();
    internal string ConnectionString { get; }

    internal static async Task<PostgresFixture> CreateAsync()
    {
        var settings = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(PostgresFactAttribute.ConnectionVariable))
        {
            Pooling = false
        };
        var admin = NpgsqlDataSource.Create(settings.ConnectionString);
        var databaseName = $"paylink_test_{Guid.NewGuid():N}";
        try
        {
            await using var create = admin.CreateCommand($"CREATE DATABASE {databaseName}");
            await create.ExecuteNonQueryAsync();
            settings.Database = databaseName;
            return new PostgresFixture(admin, databaseName, settings.ConnectionString);
        }
        catch
        {
            await admin.DisposeAsync();
            throw;
        }
    }

    internal ServiceProvider NewProvider(bool includeAuditModule = false, bool includeAccountsWalletModule = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IClock>(Clock);
        services.AddSingleton(Probe);
        services.AddPayLinkInfrastructure(ConnectionString, options =>
        {
            options.EnableWorkers = false;
            options.ApplyMigrations = false;
        });
        services.AddPayLinkMigration("test_alpha", 1, """
            CREATE SCHEMA test_alpha;
            CREATE TABLE test_alpha.participant_writes (id uuid PRIMARY KEY);
            CREATE TABLE test_alpha.consumer_effects (event_id uuid NOT NULL);
            """);
        services.AddPayLinkMigration("test_beta", 1, """
            CREATE SCHEMA test_beta;
            CREATE TABLE test_beta.participant_writes (id uuid PRIMARY KEY);
            CREATE TABLE test_beta.consumer_effects (event_id uuid NOT NULL);
            """);
        services.AddPayLinkEventType<TestEvent>("test.event", 1);
        services.AddPayLinkEventHandler<TestEvent, AlphaHandler>("test.event", 1, "test-alpha");
        services.AddPayLinkEventHandler<TestEvent, BetaHandler>("test.event", 1, "test-beta");
        services.AddPayLinkJobHandler<TestJob, ProbeJobHandler>("test.job", 1);
        if (includeAuditModule)
        {
            services.AddAuditModule();
        }
        if (includeAccountsWalletModule)
        {
            services.AddAccountsWalletModule();
        }

        return services.BuildServiceProvider(validateScopes: true);
    }

    public async ValueTask DisposeAsync()
    {
        await using var dataSource = admin;
        await using var drop = dataSource.CreateCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        await drop.ExecuteNonQueryAsync();
    }
}

internal sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; private set; } = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    internal void Advance(TimeSpan elapsed) => UtcNow += elapsed;
}

internal sealed class TestProbe
{
    internal bool FailAlpha { get; set; }
    internal ScheduledJob<TestJob>? LastJob { get; set; }
}

internal sealed record TestEvent(Guid Reference);
internal sealed record TestJob(bool Fail);

internal sealed class AlphaHandler(PostgresCommandFactory commands, TestProbe probe) : IEventHandler<TestEvent>
{
    public async Task HandleAsync(
        EventEnvelope<TestEvent> message, ITransactionContext transaction, CancellationToken cancellationToken = default)
    {
        await using var command = commands.CreateCommand(
            "INSERT INTO test_alpha.consumer_effects (event_id) VALUES (@id)", transaction);
        command.Parameters.AddWithValue("id", message.Metadata.EventId);
        await command.ExecuteNonQueryAsync(cancellationToken);
        if (probe.FailAlpha)
        {
            throw new InvalidOperationException("Simulated local consumer failure.");
        }
    }
}

internal sealed class BetaHandler(PostgresCommandFactory commands) : IEventHandler<TestEvent>
{
    public async Task HandleAsync(
        EventEnvelope<TestEvent> message, ITransactionContext transaction, CancellationToken cancellationToken = default)
    {
        await using var command = commands.CreateCommand(
            "INSERT INTO test_beta.consumer_effects (event_id) VALUES (@id)", transaction);
        command.Parameters.AddWithValue("id", message.Metadata.EventId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

internal sealed class ProbeJobHandler(TestProbe probe) : IJobHandler<TestJob>
{
    public Task HandleAsync(ScheduledJob<TestJob> job, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        probe.LastJob = job;
        return job.Payload.Fail
            ? Task.FromException(new InvalidOperationException("Simulated job failure."))
            : Task.CompletedTask;
    }
}
