namespace PayLink.BuildingBlocks.Contracts.Common;

public enum ErrorCode
{
    InvalidInput,
    Unauthenticated,
    Forbidden,
    NotFound,
    IdempotencyConflict,
    QuoteChanged,
    InsufficientFunds,
    LimitExceeded,
    AccountBlocked,
    VelocityExceeded,
    InvalidAmount,
    ServiceDisabled,
    BillerUnavailable,
    InvalidTransition,
    PendingOutcome,
    TransientInfrastructureError
}

public sealed record Result<T>
{
    private Result(T? value, ErrorCode? error, string correlationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        Value = value;
        Error = error;
        CorrelationId = correlationId;
    }

    public T? Value { get; }
    public ErrorCode? Error { get; }
    public string CorrelationId { get; }
    public bool IsSuccess => Error is null;

    public static Result<T> Success(T value, string correlationId) => new(value, null, correlationId);

    public static Result<T> Failure(ErrorCode error, string correlationId, T? details = default) =>
        new(details, error, correlationId);
}
