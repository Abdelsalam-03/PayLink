using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Reconciliation.Contracts.Commands;
using PayLink.Reconciliation.Contracts.Interfaces;
using PayLink.Reconciliation.Contracts.Queries;

namespace PayLink.Reconciliation.Presentation;

internal static class ReconciliationEndpoints
{
    internal static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/support/reconciliation").WithTags("Reconciliation");

        group.MapGet("/reports", async (
            DateOnly? cairoDay,
            Guid? billerId,
            bool? isEvidenceComplete,
            int? limit,
            string? cursor,
            IActorContext actorContext,
            IReconciliationApi reconciliationApi,
            CancellationToken ct) =>
        {
            var query = new ListReportsQuery(
                actorContext.Current,
                new PageRequest(limit ?? 50, cursor),
                cairoDay,
                billerId,
                isEvidenceComplete);

            return ToHttpResult(await reconciliationApi.ListReportsAsync(query, ct));
        }).WithName("SupportListReconciliationReports");

        group.MapGet("/reports/{id:guid}", async (
            Guid id,
            int? limit,
            string? cursor,
            IActorContext actorContext,
            IReconciliationApi reconciliationApi,
            CancellationToken ct) =>
        {
            var query = new GetReportQuery(actorContext.Current, id, new PageRequest(limit ?? 50, cursor));
            return ToHttpResult(await reconciliationApi.GetReportAsync(query, ct));
        }).WithName("SupportGetReconciliationReport");

        group.MapPost("/discrepancies/{id:guid}/review", async (
            Guid id,
            ReviewDiscrepancyHttpRequest request,
            IActorContext actorContext,
            IReconciliationApi reconciliationApi,
            CancellationToken ct) =>
        {
            var command = new MarkReviewedCommand(actorContext.Current, id, request.Reason);
            return ToHttpResult(await reconciliationApi.MarkReviewedAsync(command, ct));
        }).WithName("SupportReviewReconciliationDiscrepancy");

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
            ErrorCode.InvalidTransition => StatusCodes.Status409Conflict,
            ErrorCode.TransientInfrastructureError => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status422UnprocessableEntity
        };

        return Results.Problem(
            title: result.Error.ToString(),
            statusCode: statusCode,
            extensions: new Dictionary<string, object?> { ["correlationId"] = result.CorrelationId });
    }
}

internal sealed record ReviewDiscrepancyHttpRequest(string Reason);
