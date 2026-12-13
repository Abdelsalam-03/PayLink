using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;

namespace PayLink.Integration.Infrastructure;

internal sealed class ElectroCoV1Adapter(HttpClient client) : IBillerProviderAdapter
{
    public async Task<Result<BillerInquiryResult>> InquireAsync(
        BillerInquiryQuery query, CancellationToken cancellationToken)
    {
        if (query.Inputs?.Fields is not { } fields || !fields.TryGetValue("meterNumber", out var value) ||
            value is not { Kind: BillInputKind.String } || string.IsNullOrWhiteSpace(value.Value.GetString()))
        {
            return Result<BillerInquiryResult>.Failure(ErrorCode.InvalidInput, query.CorrelationId);
        }

        try
        {
            using var outbound = new HttpRequestMessage(HttpMethod.Get,
                $"v1/bills/{Uri.EscapeDataString(value.Value.GetString()!)}");
            BillerRequestOptions.Mark(outbound, BillerRequestKind.Inquiry);
            using var response = await client.SendAsync(outbound, cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var error = response.StatusCode switch
                {
                    HttpStatusCode.NotFound => ErrorCode.NotFound,
                    HttpStatusCode.BadRequest => ErrorCode.InvalidInput,
                    _ => ErrorCode.BillerUnavailable
                };
                return Result<BillerInquiryResult>.Failure(error, query.CorrelationId);
            }

            var bill = HasJson(response)
                ? await response.Content.ReadFromJsonAsync<InquiryReply>(cancellationToken)
                : null;
            if (bill is null || string.IsNullOrWhiteSpace(bill.BillRef) ||
                !TryReadMoney(bill.Amount, bill.Currency, out var principal))
            {
                return Result<BillerInquiryResult>.Failure(ErrorCode.TransientInfrastructureError, query.CorrelationId);
            }

            return Result<BillerInquiryResult>.Success(
                new BillerInquiryResult(principal, bill.BillRef, ExpiresAtUtc: null), query.CorrelationId);
        }
        catch (Exception error) when (IsTransportError(error, cancellationToken))
        {
            return Result<BillerInquiryResult>.Failure(ErrorCode.BillerUnavailable, query.CorrelationId);
        }
        catch (JsonException)
        {
            return Result<BillerInquiryResult>.Failure(ErrorCode.TransientInfrastructureError, query.CorrelationId);
        }
    }

    public async Task<BillerAvailabilityStatus> ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync("health", cancellationToken);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => BillerAvailabilityStatus.Available,
                HttpStatusCode.ServiceUnavailable => BillerAvailabilityStatus.Unavailable,
                _ => BillerAvailabilityStatus.Unknown
            };
        }
        catch (Exception error) when (IsTransportError(error, cancellationToken))
        {
            return BillerAvailabilityStatus.Unknown;
        }
    }

    // The dispatch coordinator will decide when this method may be called.
    public async Task<OutcomeEvidence> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        const OutcomeSource source = OutcomeSource.LiveResponse;
        var context = new QueryStatusQuery(request.PaymentReference, request.Service, null, request.Actor.CorrelationId);
        if (string.IsNullOrWhiteSpace(request.PaymentReference) || string.IsNullOrWhiteSpace(request.BillReference) ||
            decimal.Round(request.Principal.Amount, 2) != request.Principal.Amount)
        {
            return Unknown(context, source, "INVALID_EXECUTION_REQUEST");
        }

        var body = new PaymentRequest(request.PaymentReference, request.BillReference,
            request.Principal.Amount.ToString("F2", CultureInfo.InvariantCulture), request.Principal.Currency);
        using var outbound = new HttpRequestMessage(HttpMethod.Post, "v1/payments")
        {
            Content = JsonContent.Create(body)
        };
        return await ObservePaymentAsync(outbound, context, request.Principal, source, cancellationToken);
    }

    public async Task<OutcomeEvidence> QueryStatusAsync(
        QueryStatusQuery query, Money? expectedPrincipal, CancellationToken cancellationToken)
    {
        const OutcomeSource source = OutcomeSource.StatusQuery;
        if (string.IsNullOrWhiteSpace(query.PaymentReference))
        {
            return Unknown(query, source, "INVALID_PAYMENT_REFERENCE");
        }

        using var outbound = new HttpRequestMessage(HttpMethod.Get,
            $"v1/payments/{Uri.EscapeDataString(query.PaymentReference)}");
        BillerRequestOptions.Mark(outbound, BillerRequestKind.Status);
        return await ObservePaymentAsync(outbound, query, expectedPrincipal, source, cancellationToken);
    }

    private async Task<OutcomeEvidence> ObservePaymentAsync(
        HttpRequestMessage request, QueryStatusQuery query, Money? expectedPrincipal, OutcomeSource source,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            return await ReadOutcomeAsync(response, query, expectedPrincipal, source, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var reason = source == OutcomeSource.LiveResponse ? "INITIAL_TIMEOUT" : "STATUS_TIMEOUT";
            return Unknown(query, source, reason);
        }
        catch (HttpRequestException)
        {
            return Unknown(query, source, "TRANSPORT_FAILURE");
        }
        catch (JsonException)
        {
            return Unknown(query, source, "INVALID_PROVIDER_RESPONSE");
        }
    }

    private static async Task<OutcomeEvidence> ReadOutcomeAsync(
        HttpResponseMessage response, QueryStatusQuery query, Money? expectedPrincipal, OutcomeSource source,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound)
            || !HasJson(response))
        {
            return Unknown(query, source, "INCONCLUSIVE_RESPONSE");
        }

        var wire = await response.Content.ReadFromJsonAsync<PaymentReply>(cancellationToken);
        if (wire is null || wire.PaymentRef != query.PaymentReference)
        {
            return Unknown(query, source, "UNVERIFIED_OUTCOME");
        }

        if (response.StatusCode == HttpStatusCode.NotFound && source == OutcomeSource.StatusQuery &&
            wire.Status == "NOT_FOUND")
        {
            return Unknown(query, source, "REFERENCE_NOT_FOUND");
        }

        if (!TryReadMoney(wire.Amount, wire.Currency, out var principal) || expectedPrincipal != principal ||
            (query.OriginalExternalReference is { } reference && wire.ReceiptRef != reference))
        {
            return Unknown(query, source, "UNVERIFIED_OUTCOME");
        }

        if (response.StatusCode == HttpStatusCode.OK && wire.Status == "PAID" &&
            !string.IsNullOrWhiteSpace(wire.ReceiptRef))
        {
            return new OutcomeEvidence(Guid.NewGuid(), query.PaymentReference, query.Service,
                BillerOutcome.Confirmed, true, source, DateTimeOffset.UtcNow, principal,
                wire.ReceiptRef, null, query.CorrelationId);
        }

        var refusalStatus = source == OutcomeSource.LiveResponse ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.OK;
        if (response.StatusCode == refusalStatus && wire.Status == "REFUSED_FINAL" &&
            wire.ReasonCode is "DECLINED" or "INVALID_BILL" or "AMOUNT_MISMATCH")
        {
            return new OutcomeEvidence(Guid.NewGuid(), query.PaymentReference, query.Service,
                BillerOutcome.Refused, true, source, DateTimeOffset.UtcNow, principal,
                wire.ReceiptRef, "BILLER_REFUSED", query.CorrelationId);
        }

        return Unknown(query, source, "INCONCLUSIVE_RESPONSE");
    }

    private static OutcomeEvidence Unknown(QueryStatusQuery query, OutcomeSource source, string reason) =>
        new(Guid.NewGuid(), query.PaymentReference, query.Service, BillerOutcome.Unknown, false, source,
            DateTimeOffset.UtcNow, null, null, reason, query.CorrelationId);

    private static bool HasJson(HttpResponseMessage response)
    {
        var contentType = response.Content.Headers.ContentType;
        return contentType is not null &&
            string.Equals(contentType.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) &&
            (contentType.CharSet is null ||
                string.Equals(contentType.CharSet.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsTransportError(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException || error is OperationCanceledException && !cancellationToken.IsCancellationRequested;

    private static bool TryReadMoney(string? amount, string? currency, out Money principal)
    {
        principal = default;
        if (currency != "EGP" || amount is null || amount.Length < 4 || amount[^3] != '.' ||
            !decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        var whole = amount[..^3].TrimStart('0');
        var normalized = (whole.Length == 0 ? "0" : whole) + amount[^3..];
        if (value.ToString("F2", CultureInfo.InvariantCulture) != normalized)
        {
            return false;
        }

        principal = new Money(value);
        return true;
    }

    private sealed record InquiryReply(string? BillRef, string? Amount, string? Currency);

    private sealed record PaymentRequest(string PaymentRef, string BillRef, string Amount, string Currency);

    private sealed record PaymentReply(
        string? PaymentRef, string? ReceiptRef, string? Status, string? Amount, string? Currency, string? ReasonCode);
}
