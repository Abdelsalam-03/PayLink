using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.BuildingBlocks.Infrastructure.Persistence;

internal sealed class PostgresTransactionCoordinator(PostgresDatabase database) : ITransactionCoordinator
{
    private readonly AsyncLocal<bool> executing = new();

    public async Task<T> ExecuteAsync<T>(
        Func<ITransactionContext, CancellationToken, Task<TransactionDecision<T>>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (executing.Value)
        {
            throw new InvalidOperationException("Participants must use the current transaction context.");
        }

        executing.Value = true;
        try
        {
            await using var connection = await database.GetDataSource().OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var context = new PostgresTransactionContext(connection, transaction);
            TransactionDecision<T> decision;
            try
            {
                decision = await work(context, cancellationToken);
            }
            finally
            {
                context.Active = false;
            }

            if (decision.ShouldCommit)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await transaction.CommitAsync(CancellationToken.None);
            }
            else
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }

            return decision.Value;
        }
        finally
        {
            executing.Value = false;
        }
    }
}
