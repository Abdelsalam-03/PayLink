using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Payments.Contracts.Commands;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Contracts.Interfaces;
using PayLink.Payments.Contracts.Queries;

namespace PayLink.Payments.Presentation;

internal static class PaymentsEndpoints
{
    internal static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var payments = endpoints.MapGroup("/api/v1/payments").WithTags("Payments");
        payments.MapPost("/inquiries", async (
            InquiryHttpRequest body, IActorContext actor, IPaymentsApi api, CancellationToken ct) =>
            body.Inputs?.Fields is null || body.Beneficiary is null
                ? Results.Problem(title: nameof(ErrorCode.InvalidInput), statusCode: 400)
                : ToHttp(await api.InquireBillAsync(new InquiryRequest(actor.Current,
                    new ServiceKey(body.BillerId, body.ServiceId), body.Inputs, body.Beneficiary), ct)));

        payments.MapPost("", async (
            ConfirmHttpRequest body,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            IActorContext actor, IPaymentsApi api, CancellationToken ct) =>
        {
            var result = await api.ConfirmPaymentAsync(new ConfirmRequest(actor.Current,
                new ServiceKey(body.BillerId, body.ServiceId), body.Inputs, body.Beneficiary, body.AcceptedQuote,
                new OperationKey(idempotencyKey ?? "")), ct);
            return result.IsSuccess && result.Value!.Status is PaymentStatus.FundsHeld
                or PaymentStatus.SentToBiller or PaymentStatus.Unknown
                ? Results.Accepted($"/api/v1/payments/{result.Value.PaymentReference}", result.Value)
                : ToHttp(result);
        });

        payments.MapGet("/{reference}", async (
            string reference, IActorContext actor, IPaymentsApi api, CancellationToken ct) =>
            ToHttp(await api.GetPaymentAsync(new GetPaymentQuery(actor.Current, reference), ct)));

        payments.MapGet("", async (
            PaymentStatus? status, DateTimeOffset? from, DateTimeOffset? before, int? limit, string? cursor,
            IActorContext actor, IPaymentsApi api, CancellationToken ct) =>
            ToHttp(await api.ListPaymentsAsync(new ListPaymentsQuery(actor.Current,
                new PaymentListFilter(null, status, null, from, before), new PageRequest(limit ?? 50, cursor)), ct)));

        var support = endpoints.MapGroup("/api/v1/support/payments").WithTags("Payments");
        support.MapGet("/{reference}", async (
            string reference, IActorContext actor, IPaymentsApi api, CancellationToken ct) =>
            ToHttp(await api.GetPaymentHistoryAsync(new PaymentHistoryQuery(actor.Current, reference), ct)));
        support.MapPost("/{reference}/resolve-unknown", async (
            string reference, ResolveHttpRequest body, IActorContext actor, IPaymentsApi api, CancellationToken ct) =>
            ToHttp(await api.ResolveUnknownAsync(
                new ResolveUnknownRequest(actor.Current, reference, body.EvidenceId, body.Reason), ct)));
        return endpoints;
    }

    private static IResult ToHttp<T>(Result<T> result) => result.IsSuccess
        ? Results.Ok(result.Value)
        : Results.Problem(title: result.Error.ToString(), statusCode: result.Error switch
        {
            ErrorCode.InvalidInput => 400,
            ErrorCode.Unauthenticated => 401,
            ErrorCode.Forbidden => 403,
            ErrorCode.NotFound => 404,
            ErrorCode.IdempotencyConflict or ErrorCode.QuoteChanged or ErrorCode.InvalidTransition => 409,
            ErrorCode.TransientInfrastructureError => 503,
            _ => 422
        }, extensions: new Dictionary<string, object?>
        {
            ["correlationId"] = result.CorrelationId,
            ["details"] = result.Value
        });
}

internal sealed record InquiryHttpRequest(Guid BillerId, Guid ServiceId, BillInputs Inputs, Beneficiary Beneficiary);

internal sealed record ConfirmHttpRequest(
    Guid BillerId, Guid ServiceId, ValidatedInputs Inputs, Beneficiary Beneficiary, PaymentQuote AcceptedQuote);

internal sealed record ResolveHttpRequest(Guid EvidenceId, string Reason);
