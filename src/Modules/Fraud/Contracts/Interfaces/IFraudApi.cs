using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Fraud.Contracts.Commands;
using PayLink.Fraud.Contracts.DTOs;
using PayLink.Fraud.Contracts.Queries;

namespace PayLink.Fraud.Contracts.Interfaces;

public interface IFraudApi
{
    Task<Result<EligibilityResult>> PreviewEligibilityAsync(
        PreviewEligibilityQuery query, CancellationToken cancellationToken = default);

    Task<Result<EligibilityResult>> ValidateAndReserveAsync(
        EligibilityRequest request, ITransactionContext transaction, CancellationToken cancellationToken = default);

    Task<Result<LimitResult>> FinalizeLimitAsync(
        FinalizeLimitCommand command, ITransactionContext transaction, CancellationToken cancellationToken = default);

    Task<Result<LimitResult>> ReleaseLimitAsync(
        ReleaseLimitCommand command, ITransactionContext transaction, CancellationToken cancellationToken = default);

    // The caller supplies the separate T1R transaction for effects that survive admission rejection.
    Task<Result<EligibilityResult>> RecordRejectedAttemptAsync(
        RecordRejectedAttemptCommand command,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default);

    Task<Result<BlockSnapshot>> SetSupportBlockAsync(
        SetSupportBlockCommand command, CancellationToken cancellationToken = default);

    Task<Result<BlockSnapshot>> RemoveSupportBlockAsync(
        RemoveSupportBlockCommand command, CancellationToken cancellationToken = default);

    Task<Result<LimitPolicySnapshot>> GetLimitsAsync(
        GetLimitsQuery query, CancellationToken cancellationToken = default);

    Task<Result<LimitPolicySnapshot>> UpdateLimitPolicyAsync(
        UpdateLimitPolicyCommand command, CancellationToken cancellationToken = default);
}
