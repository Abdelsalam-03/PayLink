using Npgsql;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.BuildingBlocks.Infrastructure.Persistence;

/// <summary>Creates a command enlisted in the caller's transaction for a module repository.</summary>
public sealed class PostgresCommandFactory
{
    public NpgsqlCommand CreateCommand(string sql, ITransactionContext transaction)
    {
        if (transaction is not PostgresTransactionContext { Active: true } context)
        {
            throw new InvalidOperationException("A live PayLink PostgreSQL transaction is required.");
        }

        return new NpgsqlCommand(sql, context.Connection, context.Transaction);
    }
}

internal sealed class PostgresTransactionContext(NpgsqlConnection connection, NpgsqlTransaction transaction)
    : ITransactionContext
{
    internal NpgsqlConnection Connection { get; } = connection;
    internal NpgsqlTransaction Transaction { get; } = transaction;
    internal bool Active { get; set; } = true;
}
