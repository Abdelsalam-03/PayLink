using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Notifications.Contracts.Interfaces;
using PayLink.Notifications.Contracts.Queries;

namespace PayLink.Notifications.Presentation;

internal static class NotificationsEndpoints
{
    internal static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/v1/support/payments/{reference}/notifications", async (
            string reference,
            int? limit,
            string? cursor,
            IActorContext actorContext,
            INotificationsApi notificationsApi,
            CancellationToken ct) =>
        {
            var query = new GetDeliveryStatusQuery(
                actorContext.Current,
                new DeliveryReference(DeliveryReferenceKind.Payment, reference),
                new PageRequest(limit ?? 50, cursor));

            var result = await notificationsApi.GetDeliveryStatusAsync(query, ct);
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
                _ => StatusCodes.Status422UnprocessableEntity
            };

            return Results.Problem(
                title: result.Error.ToString(),
                statusCode: statusCode,
                extensions: new Dictionary<string, object?> { ["correlationId"] = result.CorrelationId });
        })
        .WithTags("Notifications")
        .WithName("SupportGetPaymentNotifications");

        return endpoints;
    }
}
