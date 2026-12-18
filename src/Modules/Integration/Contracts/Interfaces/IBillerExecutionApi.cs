using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;

namespace PayLink.Integration.Contracts.Interfaces;

public interface IBillerExecutionApi
{
    /// <summary>Acquire the unique execution claim in the caller's T2 transaction.</summary>
    Task<Result<ExecutionClaim>> ClaimExecutionAsync(
        ExecutionRequest request, ITransactionContext transaction, CancellationToken cancellationToken = default);

    /// <summary>Send once after T2 commits, using authorization issued to the worker that acquired the claim.</summary>
    /// <remarks>A recovered or ambiguous claim only permits status recovery.</remarks>
    Task<Result<DispatchResult>> DispatchClaimedPaymentAsync(
        DispatchClaimedPaymentCommand command, CancellationToken cancellationToken = default);

    Task<Result<ScheduleAck>> ScheduleStatusQueriesAsync(
        ScheduleStatusQueriesCommand command, ITransactionContext transaction, CancellationToken cancellationToken = default);
}
