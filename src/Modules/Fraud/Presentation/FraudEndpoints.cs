using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Fraud.Contracts.Commands;
using PayLink.Fraud.Contracts.Interfaces;
using PayLink.Fraud.Contracts.Queries;

namespace PayLink.Fraud.Presentation;

internal static class FraudEndpoints
{
    internal static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/v1/admin/limits").WithTags("Fraud");
        admin.MapGet("", async (VerificationLevel level, IActorContext actor, IFraudApi api, CancellationToken ct) =>
            ToHttp(await api.GetLimitsAsync(new GetLimitsQuery(actor.Current, level), ct)));
        admin.MapPut("/{level}", async (
            VerificationLevel level, LimitHttpRequest body, IActorContext actor, IFraudApi api, CancellationToken ct) =>
        {
            if (body.MinimumPrincipal < 0 || body.MaximumPrincipal < 0 || body.DailyTotalLimit < 0)
            {
                return Results.Problem(title: nameof(ErrorCode.InvalidInput), statusCode: 400);
            }

            return ToHttp(await api.UpdateLimitPolicyAsync(new UpdateLimitPolicyCommand(actor.Current, level,
                new Money(body.MinimumPrincipal), new Money(body.MaximumPrincipal), new Money(body.DailyTotalLimit),
                body.ExpectedVersion), ct));
        });

        var support = endpoints.MapGroup("/api/v1/support/accounts").WithTags("Fraud");
        support.MapPost("/{id:guid}/block", async (
            Guid id, BlockHttpRequest body, IActorContext actor, IFraudApi api, CancellationToken ct) =>
            ToHttp(await api.SetSupportBlockAsync(new SetSupportBlockCommand(actor.Current, id, body.Reason), ct)));
        support.MapPost("/{id:guid}/unblock", async (
            Guid id, BlockHttpRequest body, IActorContext actor, IFraudApi api, CancellationToken ct) =>
            ToHttp(await api.RemoveSupportBlockAsync(new RemoveSupportBlockCommand(actor.Current, id, body.Reason), ct)));
        return endpoints;
    }

    private static IResult ToHttp<T>(Result<T> result) => result.IsSuccess
        ? Results.Ok(result.Value)
        : Results.Problem(title: result.Error.ToString(), statusCode: result.Error switch
        {
            ErrorCode.InvalidInput => 400,
            ErrorCode.Forbidden => 403,
            ErrorCode.NotFound => 404,
            ErrorCode.IdempotencyConflict => 409,
            ErrorCode.TransientInfrastructureError => 503,
            _ => 422
        }, extensions: new Dictionary<string, object?> { ["correlationId"] = result.CorrelationId });
}

internal sealed record LimitHttpRequest(
    decimal MinimumPrincipal, decimal MaximumPrincipal, decimal DailyTotalLimit, long ExpectedVersion);

internal sealed record BlockHttpRequest(string Reason);
