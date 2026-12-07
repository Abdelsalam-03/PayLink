using Npgsql;

namespace PayLink.BuildingBlocks.Infrastructure.Persistence;

internal sealed class PostgresDatabase : IAsyncDisposable
{
    private readonly NpgsqlDataSource? dataSource;

    public PostgresDatabase(string? connectionString)
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            try
            {
                var settings = new NpgsqlConnectionStringBuilder(connectionString)
                {
                    Enlist = false,
                    IncludeErrorDetail = false,
                    LogParameters = false
                };
                dataSource = NpgsqlDataSource.Create(settings.ConnectionString);
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException("The PayLink PostgreSQL connection string is invalid.");
            }
        }
    }

    internal NpgsqlDataSource GetDataSource() => dataSource
        ?? throw new InvalidOperationException("Configure the PayLink PostgreSQL connection string.");

    public async ValueTask DisposeAsync()
    {
        if (dataSource is not null)
        {
            await dataSource.DisposeAsync();
        }
    }
}
