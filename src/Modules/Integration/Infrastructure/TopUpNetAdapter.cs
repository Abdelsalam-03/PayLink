using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;

namespace PayLink.Integration.Infrastructure;

internal sealed class TopUpNetAdapter(HttpClient client) : IBillerProviderAdapter
{
    public async Task<Result<BillerInquiryResult>> InquireAsync(BillerInquiryQuery query,
        CancellationToken cancellationToken)
    {
        if (!Mobile(query.Inputs, out var mobile) ||
            !query.Inputs.Fields.TryGetValue("amount", out var input) ||
            input.Kind != BillInputKind.Decimal || !input.Value.TryGetDecimal(out var amount) ||
            amount <= 0 || decimal.Round(amount, 2) != amount)
        {
            return Result<BillerInquiryResult>.Failure(ErrorCode.InvalidInput, query.CorrelationId);
        }

        try
        {
            using var outbound = new HttpRequestMessage(HttpMethod.Post, "v1/quotes")
            {
                Content = JsonContent.Create(new QuoteRequest(mobile, Format(amount), "EGP"))
            };
            BillerRequestOptions.Mark(outbound, BillerRequestKind.Inquiry);
            using var response = await client.SendAsync(outbound, cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK || !HasJson(response))
            {
                return Result<BillerInquiryResult>.Failure(ErrorCode.BillerUnavailable, query.CorrelationId);
            }

            var reply = await response.Content.ReadFromJsonAsync<QuoteReply>(cancellationToken);
            if (string.IsNullOrWhiteSpace(reply?.QuoteRef) || !TryMoney(reply.Amount, reply.Currency, out var money) ||
                money.Amount != amount || reply.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                return Result<BillerInquiryResult>.Failure(ErrorCode.TransientInfrastructureError, query.CorrelationId);
            }

            return Result<BillerInquiryResult>.Success(
                new BillerInquiryResult(money, reply.QuoteRef, reply.ExpiresAtUtc), query.CorrelationId);
        }
        catch (Exception error) when (WireFailure(error, cancellationToken))
        {
            return Result<BillerInquiryResult>.Failure(ErrorCode.BillerUnavailable, query.CorrelationId);
        }
    }

    public async Task<BillerAvailabilityStatus> ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync("health", cancellationToken);
            return response.StatusCode == HttpStatusCode.OK
                ? BillerAvailabilityStatus.Available : BillerAvailabilityStatus.Unavailable;
        }
        catch (Exception error) when (WireFailure(error, cancellationToken))
        {
            return BillerAvailabilityStatus.Unknown;
        }
    }

    public async Task<OutcomeEvidence> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        var query = new QueryStatusQuery(request.PaymentReference, request.Service, null, request.Actor.CorrelationId);
        if (!Mobile(request.Inputs, out var mobile))
        {
            return Unknown(query, OutcomeSource.LiveResponse, "INVALID_EXECUTION_REQUEST");
        }

        try
        {
            using var response = await client.PostAsJsonAsync("v1/topups",
                new TopupRequest(request.PaymentReference, request.BillReference, mobile,
                    Format(request.Principal.Amount), "EGP"), cancellationToken);
            return await ReadOutcomeAsync(response, query, request.Principal, OutcomeSource.LiveResponse,
                cancellationToken);
        }
        catch (Exception error) when (WireFailure(error, cancellationToken))
        {
            return Unknown(query, OutcomeSource.LiveResponse, "INITIAL_TIMEOUT_OR_TRANSPORT");
        }
    }

    public async Task<OutcomeEvidence> QueryStatusAsync(QueryStatusQuery query, Money? expected,
        CancellationToken cancellationToken)
    {
        try
        {
            using var outbound = new HttpRequestMessage(HttpMethod.Get,
                $"v1/topups/{Uri.EscapeDataString(query.PaymentReference)}");
            BillerRequestOptions.Mark(outbound, BillerRequestKind.Status);
            using var response = await client.SendAsync(outbound, cancellationToken);
            return await ReadOutcomeAsync(response, query, expected, OutcomeSource.StatusQuery, cancellationToken);
        }
        catch (Exception error) when (WireFailure(error, cancellationToken))
        {
            return Unknown(query, OutcomeSource.StatusQuery, "STATUS_TIMEOUT_OR_TRANSPORT");
        }
    }

    private static async Task<OutcomeEvidence> ReadOutcomeAsync(HttpResponseMessage response,
        QueryStatusQuery query, Money? expected, OutcomeSource source, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return Unknown(query, source, "REFERENCE_NOT_FOUND");
        }

        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Accepted) || !HasJson(response))
        {
            return Unknown(query, source, "INCONCLUSIVE_RESPONSE");
        }

        try
        {
            var reply = await response.Content.ReadFromJsonAsync<TopupReply>(cancellationToken);
            if (reply?.ClientRef != query.PaymentReference || string.IsNullOrWhiteSpace(reply.ProviderRef) ||
                !TryMoney(reply.Amount, reply.Currency, out var money) || expected != money ||
                query.OriginalExternalReference is { } original && reply.ProviderRef != original)
            {
                return Unknown(query, source, "UNVERIFIED_OUTCOME");
            }

            return reply.Status switch
            {
                "accepted" when response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK =>
                    Evidence(query, source, BillerOutcome.Accepted, false, money, reply.ProviderRef, null),
                "success" when response.StatusCode == HttpStatusCode.OK =>
                    Evidence(query, source, BillerOutcome.Confirmed, true, money, reply.ProviderRef, null),
                "failed" when response.StatusCode == HttpStatusCode.OK && reply.FailureCode == "FINAL_NO_TOPUP" =>
                    Evidence(query, source, BillerOutcome.Refused, true, money, reply.ProviderRef, "FINAL_NO_TOPUP"),
                _ => Unknown(query, source, "INCONCLUSIVE_RESPONSE")
            };
        }
        catch (JsonException)
        {
            return Unknown(query, source, "INVALID_PROVIDER_RESPONSE");
        }
    }

    private static OutcomeEvidence Evidence(QueryStatusQuery query, OutcomeSource source, BillerOutcome outcome,
        bool authoritative, Money principal, string providerRef, string? reason) =>
        new(Guid.NewGuid(), query.PaymentReference, query.Service, outcome, authoritative, source,
            DateTimeOffset.UtcNow, principal, providerRef, reason, query.CorrelationId);

    private static OutcomeEvidence Unknown(QueryStatusQuery query, OutcomeSource source, string reason) =>
        new(Guid.NewGuid(), query.PaymentReference, query.Service, BillerOutcome.Unknown, false, source,
            DateTimeOffset.UtcNow, null, null, reason, query.CorrelationId);

    private static bool Mobile(ValidatedInputs? inputs, out string mobile)
    {
        mobile = "";
        if (inputs is null || !inputs.Fields.TryGetValue("mobile", out var input) ||
            input.Kind != BillInputKind.String)
        {
            return false;
        }

        mobile = input.Value.GetString() ?? "";
        return !string.IsNullOrWhiteSpace(mobile);
    }

    private static string Format(decimal amount) => amount.ToString("F2", CultureInfo.InvariantCulture);

    internal static bool TryMoney(string? amount, string? currency, out Money money)
    {
        money = default;
        if (currency != "EGP" || amount is null ||
            !decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
            value < 0 || amount != Format(value))
        {
            return false;
        }

        money = new Money(value);
        return true;
    }

    private static bool HasJson(HttpResponseMessage response) =>
        response.Content.Headers.ContentType?.MediaType == "application/json";

    private static bool WireFailure(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or JsonException ||
        error is OperationCanceledException && !cancellationToken.IsCancellationRequested;

    private sealed record QuoteRequest(string Mobile, string Amount, string Currency);
    private sealed record QuoteReply(string? QuoteRef, string? Amount, string? Currency,
        DateTimeOffset ExpiresAtUtc);
    private sealed record TopupRequest(string ClientRef, string QuoteRef, string Mobile, string Amount, string Currency);
    private sealed record TopupReply(string? ClientRef, string? ProviderRef, string? Status,
        string? Amount, string? Currency, string? FailureCode);
}
