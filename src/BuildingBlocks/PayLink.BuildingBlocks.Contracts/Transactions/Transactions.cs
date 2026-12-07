namespace PayLink.BuildingBlocks.Contracts.Transactions;

/// <summary>A short-lived transaction shared explicitly with participating modules.</summary>
public interface ITransactionContext
{
}

/// <summary>The caller chooses whether work returning normally is committed.</summary>
public readonly record struct TransactionDecision<T>
{
    private TransactionDecision(T value, bool shouldCommit)
    {
        Value = value;
        ShouldCommit = shouldCommit;
    }

    public T Value { get; }
    public bool ShouldCommit { get; }

    public static TransactionDecision<T> Commit(T value) => new(value, true);

    public static TransactionDecision<T> Rollback(T value) => new(value, false);
}

public interface ITransactionCoordinator
{
    /// <summary>Executes one database unit of work. Exceptions and cancellation roll it back.</summary>
    Task<T> ExecuteAsync<T>(
        Func<ITransactionContext, CancellationToken, Task<TransactionDecision<T>>> work,
        CancellationToken cancellationToken = default);
}
