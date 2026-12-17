using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Fees.Contracts.Commands;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Contracts.Interfaces;
using PayLink.Fees.Contracts.Queries;
using PayLink.Fees.Domain;

namespace PayLink.Fees.Application;

internal sealed class CommissionsService(
    IFeesRepository repository,
    ITransactionCoordinator coordinator,
    IClock clock) : ICommissionsApi
{
    public async Task<Result<CommissionRecord>> RecordCommissionAsync(
        RecordCommissionCommand command,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var correlationId = Guid.NewGuid().ToString("N");

        if (!FeeRuleValidator.IsValid(command, out _))
        {
            return Result<CommissionRecord>.Failure(ErrorCode.InvalidInput, correlationId);
        }

        var existingByRef = await repository.GetCommissionByPaymentReferenceAsync(
            command.PaymentReference, transaction, cancellationToken);
        if (existingByRef is not null)
        {
            return MatchesCommand(existingByRef, command)
                ? Result<CommissionRecord>.Success(existingByRef, correlationId)
                : Result<CommissionRecord>.Failure(ErrorCode.IdempotencyConflict, correlationId);
        }

        var existingByKey = await repository.GetCommissionByOperationKeyAsync(
            command.OperationKey.Value, transaction, cancellationToken);
        if (existingByKey is not null)
        {
            return MatchesCommand(existingByKey, command)
                ? Result<CommissionRecord>.Success(existingByKey, correlationId)
                : Result<CommissionRecord>.Failure(ErrorCode.IdempotencyConflict, correlationId);
        }

        var record = new CommissionRecord(
            Guid.NewGuid(),
            command.PaymentReference,
            command.AgentAccountId,
            MoneyMath.Round(command.FeeBase),
            command.AgreedRate,
            MoneyMath.Round(command.Amount),
            command.OperationKey,
            clock.UtcNow);

        var inserted = await repository.InsertCommissionAsync(record, transaction, cancellationToken);
        return Result<CommissionRecord>.Success(inserted, correlationId);
    }

    public Task<Result<CommissionRecord>> GetCommissionAsync(
        GetCommissionQuery query,
        CancellationToken cancellationToken = default)
    {
        var correlationId = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(query.PaymentReference))
        {
            return Task.FromResult(Result<CommissionRecord>.Failure(ErrorCode.InvalidInput, correlationId));
        }

        return coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var record = await repository.GetCommissionByPaymentReferenceAsync(query.PaymentReference, tx, ct);
            var result = record is null
                ? Result<CommissionRecord>.Failure(ErrorCode.NotFound, correlationId)
                : Result<CommissionRecord>.Success(record, correlationId);
            return TransactionDecision<Result<CommissionRecord>>.Rollback(result);
        }, cancellationToken);
    }

    private static bool MatchesCommand(CommissionRecord existing, RecordCommissionCommand command) =>
        string.Equals(existing.PaymentReference, command.PaymentReference, StringComparison.Ordinal)
        && existing.AgentAccountId == command.AgentAccountId
        && existing.FeeBase == MoneyMath.Round(command.FeeBase)
        && existing.AgreedRate == command.AgreedRate
        && existing.Amount == MoneyMath.Round(command.Amount)
        && string.Equals(existing.OperationKey.Value, command.OperationKey.Value, StringComparison.Ordinal);
}
