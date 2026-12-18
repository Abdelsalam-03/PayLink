using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;

namespace PayLink.Integration.Infrastructure;

internal sealed class ElectroCoV2Adapter(HttpClient client, ElectroCoV1Configuration configuration,
    IClock? clock = null) : IBillerProviderAdapter
{
    public async Task<Result<BillerInquiryResult>> InquireAsync(BillerInquiryQuery query,
        CancellationToken cancellationToken)
    {
        if (query.Inputs?.Fields is not { } fields || !fields.TryGetValue("meterNumber", out var value) ||
            value is not { Kind: BillInputKind.String } || string.IsNullOrWhiteSpace(value.Value.GetString()))
            return Result<BillerInquiryResult>.Failure(ErrorCode.InvalidInput, query.CorrelationId);

        try
        {
            using var request = Request(HttpMethod.Get,
                $"v2/invoices/{Uri.EscapeDataString(value.Value.GetString()!)}");
            BillerRequestOptions.Mark(request, BillerRequestKind.Inquiry);
            await SignAsync(request, cancellationToken);
            using var response = await client.SendAsync(request, cancellationToken);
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

            var reply = HasJson(response)
                ? await response.Content.ReadFromJsonAsync<InvoiceReply>(cancellationToken)
                : null;
            if (reply is null || string.IsNullOrWhiteSpace(reply.InvoiceId) || reply.Currency != "EGP" ||
                !ElectroCoV2Amount.TryToEgp(reply.DuePiasters, out var principal))
                return Result<BillerInquiryResult>.Failure(ErrorCode.TransientInfrastructureError,
                    query.CorrelationId);

            return Result<BillerInquiryResult>.Success(
                new BillerInquiryResult(principal, reply.InvoiceId, null), query.CorrelationId);
        }
        catch (Exception error) when (IsTransportError(error, cancellationToken))
        {
            return Result<BillerInquiryResult>.Failure(ErrorCode.BillerUnavailable, query.CorrelationId);
        }
        catch (JsonException)
        {
            return Result<BillerInquiryResult>.Failure(ErrorCode.TransientInfrastructureError,
                query.CorrelationId);
        }
    }

    public async Task<BillerAvailabilityStatus> ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = Request(HttpMethod.Get, "health");
            await SignAsync(request, cancellationToken);
            using var response = await client.SendAsync(request, cancellationToken);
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

    public async Task<OutcomeEvidence> ExecuteAsync(ExecutionRequest execution,
        CancellationToken cancellationToken)
    {
        const OutcomeSource source = OutcomeSource.LiveResponse;
        var context = new QueryStatusQuery(execution.PaymentReference, execution.Service, null,
            execution.Actor.CorrelationId);
        if (string.IsNullOrWhiteSpace(execution.PaymentReference) ||
            string.IsNullOrWhiteSpace(execution.BillReference) ||
            !ElectroCoV2Amount.TryToPiasters(execution.Principal, out var piasters))
            return Unknown(context, source, "INVALID_EXECUTION_REQUEST");

        using var request = Request(HttpMethod.Post, "v2/charges");
        request.Content = JsonContent.Create(new ChargeRequest(execution.PaymentReference,
            execution.BillReference, piasters, execution.Principal.Currency));
        await SignAsync(request, cancellationToken);
        return await ObserveAsync(request, context, execution.Principal, source, cancellationToken);
    }

    public async Task<OutcomeEvidence> QueryStatusAsync(QueryStatusQuery query, Money? expectedPrincipal,
        CancellationToken cancellationToken)
    {
        const OutcomeSource source = OutcomeSource.StatusQuery;
        if (string.IsNullOrWhiteSpace(query.PaymentReference))
            return Unknown(query, source, "INVALID_PAYMENT_REFERENCE");

        using var request = Request(HttpMethod.Get,
            $"v2/charges/{Uri.EscapeDataString(query.PaymentReference)}");
        BillerRequestOptions.Mark(request, BillerRequestKind.Status);
        await SignAsync(request, cancellationToken);
        return await ObserveAsync(request, query, expectedPrincipal, source, cancellationToken);
    }

    private HttpRequestMessage Request(HttpMethod method, string path) =>
        new(method, new Uri(client.BaseAddress ?? configuration.BaseAddress ??
            throw new InvalidOperationException("ElectroCo BaseUrl is not configured."), path));

    private Task SignAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        ElectroCoV2Signer.SignAsync(request, configuration.SigningKey ??
            throw new InvalidOperationException("ElectroCo v2 signing key is not configured."),
            clock?.UtcNow ?? DateTimeOffset.UtcNow, cancellationToken);

    private async Task<OutcomeEvidence> ObserveAsync(HttpRequestMessage request, QueryStatusQuery query,
        Money? expectedPrincipal, OutcomeSource source, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity or
                HttpStatusCode.NotFound) || !HasJson(response))
                return Unknown(query, source, "INCONCLUSIVE_RESPONSE");

            var reply = await response.Content.ReadFromJsonAsync<ChargeReply>(cancellationToken);
            if (reply is null || reply.ClientTxnId != query.PaymentReference)
                return Unknown(query, source, "UNVERIFIED_OUTCOME");
            if (response.StatusCode == HttpStatusCode.NotFound && source == OutcomeSource.StatusQuery &&
                reply.State == "NOT_FOUND")
                return Unknown(query, source, "REFERENCE_NOT_FOUND");

            if (reply.Currency != "EGP" ||
                !ElectroCoV2Amount.TryToEgp(reply.ChargedPiasters, out var principal) ||
                expectedPrincipal != principal ||
                query.OriginalExternalReference is { } reference && reply.ProviderTxnId != reference)
                return Unknown(query, source, "UNVERIFIED_OUTCOME");

            if (response.StatusCode == HttpStatusCode.OK && reply.State == "SETTLED" &&
                !string.IsNullOrWhiteSpace(reply.ProviderTxnId))
                return Evidence(query, BillerOutcome.Confirmed, source, principal, reply.ProviderTxnId, null);

            var refusalStatus = source == OutcomeSource.LiveResponse ?
                HttpStatusCode.UnprocessableEntity : HttpStatusCode.OK;
            if (response.StatusCode == refusalStatus && reply.State == "REJECTED_FINAL" &&
                reply.DeclineCode is "DECLINED" or "INVALID_BILL" or "AMOUNT_MISMATCH")
                return Evidence(query, BillerOutcome.Refused, source, principal, reply.ProviderTxnId,
                    "BILLER_REFUSED");

            return Unknown(query, source, "INCONCLUSIVE_RESPONSE");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unknown(query, source, source == OutcomeSource.LiveResponse ? "INITIAL_TIMEOUT" :
                "STATUS_TIMEOUT");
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

    private OutcomeEvidence Evidence(QueryStatusQuery query, BillerOutcome outcome, OutcomeSource source,
        Money principal, string? reference, string? reason) =>
        new(Guid.NewGuid(), query.PaymentReference, query.Service, outcome, true, source,
            clock?.UtcNow ?? DateTimeOffset.UtcNow, principal, reference, reason, query.CorrelationId);

    private OutcomeEvidence Unknown(QueryStatusQuery query, OutcomeSource source, string reason) =>
        new(Guid.NewGuid(), query.PaymentReference, query.Service, BillerOutcome.Unknown, false, source,
            clock?.UtcNow ?? DateTimeOffset.UtcNow, null, null, reason, query.CorrelationId);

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

    private sealed record InvoiceReply(string? InvoiceId, long? DuePiasters, string? Currency);
    private sealed record ChargeRequest(string ClientTxnId, string InvoiceId, long ChargePiasters, string Currency);
    private sealed record ChargeReply(string? ClientTxnId, string? ProviderTxnId, string? State,
        long? ChargedPiasters, string? Currency, string? DeclineCode);
}
