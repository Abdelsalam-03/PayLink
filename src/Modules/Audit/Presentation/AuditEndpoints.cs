using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.Audit.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Audit.Presentation;

internal static class AuditEndpoints
{
    internal static IEndpointRouteBuilder MapAuditHistory(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/audit/history", GetAuditHistoryAsync)
            .RequireAuthorization()
            .WithName("GetAuditHistory");
        return endpoints;
    }

    private static async Task<IResult> GetAuditHistoryAsync(
        IActorContext actorContext,
        IAuditApi audit,
        string? targetType,
        string? targetId,
        string? paymentReference,
        int? limit,
        string? cursor,
        CancellationToken cancellationToken)
    {
        var target = targetType is null && targetId is null
            ? null
            : new AuditTarget(targetType ?? string.Empty, targetId ?? string.Empty);
        var query = new AuditHistoryQuery(
            actorContext.Current,
            target,
            paymentReference,
            new PageRequest(limit ?? 50, cursor));
        var result = await audit.GetAuditHistoryAsync(query, cancellationToken);

        if (result.IsSuccess)
        {
            return Results.Ok(result.Value
                ?? throw new InvalidOperationException("A successful audit history result has no page."));
        }

        return result.Error switch
        {
            ErrorCode.Unauthenticated => CreateProblem(StatusCodes.Status401Unauthorized,
                "Authentication is required to view audit history.", result.CorrelationId),
            ErrorCode.Forbidden => CreateProblem(StatusCodes.Status403Forbidden,
                "The actor cannot view audit history.", result.CorrelationId),
            ErrorCode.InvalidInput => CreateProblem(StatusCodes.Status400BadRequest,
                "The audit history query is invalid.", result.CorrelationId),
            _ => throw new InvalidOperationException($"Unexpected audit history error: {result.Error}.")
        };
    }

    private static IResult CreateProblem(int statusCode, string title, string correlationId) =>
        Results.Problem(
            statusCode: statusCode,
            title: title,
            extensions: new Dictionary<string, object?> { ["correlationId"] = correlationId });
}
