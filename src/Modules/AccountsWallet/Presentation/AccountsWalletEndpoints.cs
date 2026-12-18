using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PayLink.AccountsWallet.Contracts.Commands;
using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.AccountsWallet.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.AccountsWallet.Presentation;

internal static class AccountsWalletEndpoints
{
    internal static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/accounts/register", RegisterCustomerAsync).WithName("RegisterCustomer");
        endpoints.MapPost("/api/accounts/verify-mobile", VerifyMobileAsync).WithName("VerifyMobile");
        endpoints.MapPost("/api/accounts/resend-code", ResendCodeAsync).WithName("ResendCode");
        endpoints.MapPost("/api/accounts/login", LoginAsync).WithName("Login");
        endpoints.MapPost("/api/accounts/verification/request", RequestVerificationAsync).WithName("RequestVerification");
        endpoints.MapPost("/api/accounts/verification/review", ReviewVerificationAsync).WithName("ReviewVerification");
        endpoints.MapGet("/api/accounts/{accountId:guid}", GetAccountAsync).WithName("GetAccount");

        endpoints.MapGet("/api/wallets/balance", GetWalletBalanceAsync).WithName("GetWalletBalance");
        endpoints.MapGet("/api/wallets/{walletId:guid}/history", GetWalletHistoryAsync).WithName("GetWalletHistory");
        endpoints.MapPost("/api/wallets/top-up", TopUpCustomerAsync).WithName("TopUpCustomer");
        endpoints.MapPost("/api/wallets/agent-funding/simulate", FundAgentSimulationAsync).WithName("FundAgentSimulation");
        endpoints.MapGet("/api/wallets/holds/{paymentReference}", GetHoldAsync).WithName("GetHold");
        endpoints.MapGet("/api/wallets/payment/{paymentReference}/movements", GetPaymentMovementsAsync).WithName("GetPaymentMovements");
        return endpoints;
    }

    private static Task<IResult> RegisterCustomerAsync(RegisterCustomerCommand command, IAccountsApi accounts, CancellationToken cancellationToken) =>
        ExecuteAsync(accounts.RegisterCustomerAsync(command, cancellationToken));

    private static Task<IResult> VerifyMobileAsync(VerifyMobileCommand command, IAccountsApi accounts, CancellationToken cancellationToken) =>
        ExecuteAsync(accounts.VerifyMobileAsync(command, cancellationToken));

    private static Task<IResult> ResendCodeAsync(ResendCodeCommand command, IAccountsApi accounts, CancellationToken cancellationToken) =>
        ExecuteAsync(accounts.ResendCodeAsync(command, cancellationToken));

    private static Task<IResult> LoginAsync(LoginCommand command, IAccountsApi accounts, CancellationToken cancellationToken) =>
        ExecuteAsync(accounts.LoginAsync(command, cancellationToken));

    private static async Task<IResult> RequestVerificationAsync(
        RequestVerificationCommand command, IAccountsApi accounts, CancellationToken cancellationToken) =>
        await ExecuteAsync(accounts.RequestVerificationAsync(command, cancellationToken));

    private static async Task<IResult> ReviewVerificationAsync(
        ReviewVerificationCommand command, IAccountsApi accounts, CancellationToken cancellationToken) =>
        await ExecuteAsync(accounts.ReviewVerificationAsync(command, cancellationToken));

    private static async Task<IResult> GetAccountAsync(
        Guid accountId, IActorContext actorContext, IAccountsApi accounts, CancellationToken cancellationToken)
    {
        var result = await accounts.GetAccountAsync(
            new GetAccountQuery(actorContext.Current, accountId),
            cancellationToken: cancellationToken);
        return await ExecuteAsync(Task.FromResult(result));
    }

    private static async Task<IResult> GetWalletBalanceAsync(
        Guid? accountId,
        Guid? walletId,
        IActorContext actorContext,
        IWalletApi wallets,
        CancellationToken cancellationToken)
    {
        var result = await wallets.GetWalletBalanceAsync(
            new WalletBalanceQuery(actorContext.Current, accountId, walletId),
            cancellationToken: cancellationToken);
        return await ExecuteAsync(Task.FromResult(result));
    }

    private static async Task<IResult> GetWalletHistoryAsync(
        Guid walletId,
        int? limit,
        string? cursor,
        IActorContext actorContext,
        IWalletApi wallets,
        CancellationToken cancellationToken)
    {
        var result = await wallets.GetWalletHistoryAsync(
            new WalletHistoryQuery(actorContext.Current, walletId, new PageRequest(limit ?? 50, cursor)),
            cancellationToken);
        return await ExecuteAsync(Task.FromResult(result));
    }

    private static Task<IResult> TopUpCustomerAsync(TopUpCustomerCommand command, IWalletApi wallets, CancellationToken cancellationToken) =>
        ExecuteAsync(wallets.TopUpCustomerAsync(command, cancellationToken));

    private static Task<IResult> FundAgentSimulationAsync(FundAgentSimulationCommand command, IWalletApi wallets, CancellationToken cancellationToken) =>
        ExecuteAsync(wallets.FundAgentSimulationAsync(command, cancellationToken));

    private static async Task<IResult> GetHoldAsync(
        string paymentReference, IActorContext actorContext, IWalletApi wallets, CancellationToken cancellationToken)
    {
        var result = await wallets.GetHoldAsync(
            new PaymentWalletQuery(actorContext.Current, paymentReference),
            cancellationToken);
        return await ExecuteAsync(Task.FromResult(result));
    }

    private static async Task<IResult> GetPaymentMovementsAsync(
        string paymentReference, IActorContext actorContext, IWalletApi wallets, CancellationToken cancellationToken)
    {
        var result = await wallets.GetPaymentMovementsAsync(
            new PaymentWalletQuery(actorContext.Current, paymentReference),
            cancellationToken);
        return await ExecuteAsync(Task.FromResult(result));
    }

    private static async Task<IResult> ExecuteAsync<T>(Task<Result<T>> operation)
    {
        var result = await operation;
        return result.IsSuccess
            ? Results.Ok(result.Value)
            : result.Error switch
            {
                ErrorCode.Unauthenticated => Problem(StatusCodes.Status401Unauthorized, "Authentication is required.", result.CorrelationId),
                ErrorCode.Forbidden => Problem(StatusCodes.Status403Forbidden, "The actor is not allowed to perform this operation.", result.CorrelationId),
                ErrorCode.InvalidInput => Problem(StatusCodes.Status400BadRequest, "The request is invalid.", result.CorrelationId),
                ErrorCode.NotFound => Problem(StatusCodes.Status404NotFound, "The requested resource was not found.", result.CorrelationId),
                ErrorCode.InsufficientFunds => Problem(StatusCodes.Status409Conflict, "Insufficient funds.", result.CorrelationId),
                ErrorCode.InvalidTransition => Problem(StatusCodes.Status409Conflict, "The operation is not valid in the current state.", result.CorrelationId),
                ErrorCode.IdempotencyConflict => Problem(StatusCodes.Status409Conflict, "The operation conflicts with existing state.", result.CorrelationId),
                _ => Problem(StatusCodes.Status500InternalServerError, "An unexpected error occurred.", result.CorrelationId)
            };
    }

    private static IResult Problem(int status, string title, string correlationId) =>
        Results.Problem(statusCode: status, title: title,
            extensions: new Dictionary<string, object?> { ["correlationId"] = correlationId });
}
