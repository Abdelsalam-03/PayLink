using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Fees.Contracts.Commands;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Contracts.Interfaces;
using PayLink.Fees.Contracts.Queries;

namespace PayLink.Fees.Presentation;

internal static class FeesEndpoints
{
    internal static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/admin").WithTags("Fees");

        group.MapGet("/fees", async (
            Guid? billerId,
            Guid? serviceId,
            bool? activeOnly,
            int? limit,
            string? cursor,
            IActorContext actorContext,
            IFeesApi feesApi,
            CancellationToken ct) =>
        {
            ServiceKey? service = billerId.HasValue && serviceId.HasValue
                ? new ServiceKey(billerId.Value, serviceId.Value)
                : null;
            var query = new GetFeeRulesQuery(
                actorContext.Current,
                new PageRequest(limit ?? 50, cursor),
                billerId,
                service,
                activeOnly ?? false);

            var result = await feesApi.GetFeeRulesAsync(query, ct);
            return ToHttpResult(result);
        }).WithName("AdminListFeeRules");

        group.MapPut("/fees/{ruleId:guid}", async (
            Guid ruleId,
            UpsertFeeRuleHttpRequest request,
            IActorContext actorContext,
            IFeesApi feesApi,
            CancellationToken ct) =>
        {
            var command = new UpsertFeeRuleCommand(
                actorContext.Current,
                ruleId,
                new ServiceKey(request.BillerId, request.ServiceId),
                request.Rule,
                request.IsActive,
                request.ExpectedVersion);

            var result = await feesApi.UpsertFeeRuleAsync(command, ct);
            return ToHttpResult(result);
        }).WithName("AdminUpsertFeeRule");

        group.MapPut("/promotions/{billerId:guid}", async (
            Guid billerId,
            SetPromotionHttpRequest request,
            IActorContext actorContext,
            IFeesApi feesApi,
            CancellationToken ct) =>
        {
            var command = new SetPromotionCommand(
                actorContext.Current,
                billerId,
                request.StartsOn,
                request.EndsOnInclusive,
                request.ExpectedVersion);

            var result = await feesApi.SetPromotionAsync(command, ct);
            return ToHttpResult(result);
        }).WithName("AdminSetPromotion");

        return endpoints;
    }

    private static IResult ToHttpResult<T>(Result<T> result)
    {
        if (result.IsSuccess)
        {
            return Results.Ok(result.Value);
        }

        var statusCode = result.Error switch
        {
            ErrorCode.InvalidInput => StatusCodes.Status400BadRequest,
            ErrorCode.Unauthenticated => StatusCodes.Status401Unauthorized,
            ErrorCode.Forbidden => StatusCodes.Status403Forbidden,
            ErrorCode.NotFound => StatusCodes.Status404NotFound,
            ErrorCode.IdempotencyConflict => StatusCodes.Status409Conflict,
            ErrorCode.TransientInfrastructureError => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status422UnprocessableEntity
        };

        return Results.Problem(
            title: result.Error.ToString(),
            statusCode: statusCode,
            extensions: new Dictionary<string, object?> { ["correlationId"] = result.CorrelationId });
    }
}

internal sealed record UpsertFeeRuleHttpRequest(
    Guid BillerId,
    Guid ServiceId,
    FeeRuleDefinition Rule,
    bool IsActive,
    long? ExpectedVersion);

internal sealed record SetPromotionHttpRequest(
    DateOnly StartsOn,
    DateOnly EndsOnInclusive,
    long? ExpectedVersion);
