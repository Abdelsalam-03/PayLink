using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.BuildingBlocks.Infrastructure.Persistence;

internal sealed record DatabaseMigration(string Owner, int Version, string Sql)
{
    internal string Checksum { get; } = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Sql.ReplaceLineEndings("\n"))));
}

internal sealed class MigrationRunner
{
    private const string FoundationOwner = "paylink_technical";
    private readonly ITransactionCoordinator coordinator;
    private readonly PostgresCommandFactory commands;
    private readonly DatabaseMigration[] migrations;

    public MigrationRunner(
        ITransactionCoordinator coordinator,
        PostgresCommandFactory commands,
        IEnumerable<DatabaseMigration> moduleMigrations)
    {
        this.coordinator = coordinator;
        this.commands = commands;
        var assembly = typeof(MigrationRunner).Assembly;
        using var stream = assembly.GetManifestResourceStream(
            $"{assembly.GetName().Name}.Migrations.001_technical.sql")
            ?? throw new InvalidOperationException("The shared technical migration resource is missing.");
        using var reader = new StreamReader(stream);

        var owned = moduleMigrations.OrderBy(migration => migration.Owner, StringComparer.Ordinal)
            .ThenBy(migration => migration.Version)
            .ToArray();
        if (owned.Any(migration => migration.Owner == FoundationOwner)
            || owned.DistinctBy(migration => (migration.Owner, migration.Version)).Count() != owned.Length)
        {
            throw new InvalidOperationException("Each migration must have a unique owner and version.");
        }

        migrations = [new DatabaseMigration(FoundationOwner, 1, reader.ReadToEnd()), .. owned];
    }

    internal Task ApplyAsync(CancellationToken cancellationToken) =>
        coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            // Serialize concurrent startup across processes. The lock is released on commit or rollback.
            await using var bootstrap = commands.CreateCommand("""
                SELECT pg_advisory_xact_lock(607938085102157829);
                CREATE SCHEMA IF NOT EXISTS paylink_technical;
                CREATE TABLE IF NOT EXISTS paylink_technical.schema_migrations (
                    owner text NOT NULL,
                    version integer NOT NULL,
                    checksum text NOT NULL,
                    PRIMARY KEY (owner, version)
                );
                """, transaction);
            await bootstrap.ExecuteNonQueryAsync(ct);

            var applied = await GetAppliedAsync(transaction, ct);
            foreach (var migration in migrations)
            {
                if (applied.TryGetValue((migration.Owner, migration.Version), out var checksum))
                {
                    if (checksum != migration.Checksum)
                    {
                        throw new InvalidOperationException("An applied PayLink migration was changed.");
                    }

                    continue;
                }

                await using var ddl = commands.CreateCommand(migration.Sql, transaction);
                await ddl.ExecuteNonQueryAsync(ct);
                await using var entry = commands.CreateCommand("""
                    INSERT INTO paylink_technical.schema_migrations (owner, version, checksum)
                    VALUES (@owner, @version, @checksum);
                    """, transaction);
                entry.Parameters.AddWithValue("owner", migration.Owner);
                entry.Parameters.AddWithValue("version", migration.Version);
                entry.Parameters.AddWithValue("checksum", migration.Checksum);
                await entry.ExecuteNonQueryAsync(ct);
            }

            return TransactionDecision<bool>.Commit(true);
        }, cancellationToken);

    internal Task<bool> IsReadyAsync(CancellationToken cancellationToken) =>
        coordinator.ExecuteAsync(async (transaction, ct) =>
        {
            var applied = await GetAppliedAsync(transaction, ct);
            var current = migrations.All(migration =>
                applied.TryGetValue((migration.Owner, migration.Version), out var checksum)
                && checksum == migration.Checksum);
            return TransactionDecision<bool>.Rollback(current);
        }, cancellationToken);

    private async Task<Dictionary<(string Owner, int Version), string>> GetAppliedAsync(
        ITransactionContext transaction,
        CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand(
            "SELECT owner, version, checksum FROM paylink_technical.schema_migrations",
            transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var applied = new Dictionary<(string Owner, int Version), string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            applied.Add((reader.GetString(0), reader.GetInt32(1)), reader.GetString(2));
        }

        return applied;
    }
}

internal sealed class PostgresReadinessCheck(MigrationRunner migrations) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await migrations.IsReadyAsync(cancellationToken)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("PayLink database migrations are pending.");
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("The PayLink database is unavailable or uninitialized.");
        }
    }
}
