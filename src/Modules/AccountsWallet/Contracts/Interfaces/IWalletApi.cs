using System.Collections.Immutable;
using PayLink.AccountsWallet.Contracts.Commands;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.AccountsWallet.Contracts.Interfaces;

public interface IWalletApi
{
    Task<Result<WalletSnapshot>> GetWalletBalanceAsync(
        WalletBalanceQuery query, ITransactionContext? transaction = null, CancellationToken cancellationToken = default);

    Task<Result<Page<MovementView>>> GetWalletHistoryAsync(
        WalletHistoryQuery query, CancellationToken cancellationToken = default);

    Task<Result<TopUpResult>> TopUpCustomerAsync(
        TopUpCustomerCommand command, CancellationToken cancellationToken = default);

    Task<Result<MovementResult>> FundAgentSimulationAsync(
        FundAgentSimulationCommand command, CancellationToken cancellationToken = default);

    // The hold operations join the authorized orchestrator's transaction.
    Task<Result<HoldResult>> ReserveFundsAsync(
        HoldRequest request, ITransactionContext transaction, CancellationToken cancellationToken = default);

    Task<Result<MovementResult>> CaptureFundsAsync(
        CaptureRequest request, ITransactionContext transaction, CancellationToken cancellationToken = default);

    Task<Result<MovementResult>> ReleaseFundsAsync(
        ReleaseFundsRequest request, ITransactionContext transaction, CancellationToken cancellationToken = default);

    Task<Result<HoldSnapshot>> GetHoldAsync(
        PaymentWalletQuery query, CancellationToken cancellationToken = default);

    Task<Result<ImmutableArray<MovementView>>> GetPaymentMovementsAsync(
        PaymentWalletQuery query, CancellationToken cancellationToken = default);
}
