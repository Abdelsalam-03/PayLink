using PayLink.AccountsWallet.Contracts.Commands;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.AccountsWallet.Contracts.Interfaces;

public interface IAccountsApi
{
    Task<Result<AccountRegistration>> RegisterCustomerAsync(
        RegisterCustomerCommand command, CancellationToken cancellationToken = default);

    Task<Result<VerificationResult>> VerifyMobileAsync(
        VerifyMobileCommand command, CancellationToken cancellationToken = default);

    Task<Result<VerificationResult>> ResendCodeAsync(
        ResendCodeCommand command, CancellationToken cancellationToken = default);

    Task<Result<AuthSession>> LoginAsync(
        LoginCommand command, CancellationToken cancellationToken = default);

    Task<Result<VerificationResult>> RequestVerificationAsync(
        RequestVerificationCommand command, CancellationToken cancellationToken = default);

    Task<Result<VerificationResult>> ReviewVerificationAsync(
        ReviewVerificationCommand command, CancellationToken cancellationToken = default);

    // The current-account route selects the authenticated account. T1 can pass its transaction.
    Task<Result<AccountSnapshot>> GetAccountAsync(
        GetAccountQuery query, ITransactionContext? transaction = null, CancellationToken cancellationToken = default);
}
