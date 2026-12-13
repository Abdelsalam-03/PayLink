using System.Globalization;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;

namespace PayLink.Integration.Infrastructure;

internal sealed class AquaCoAdapter(HttpClient client) : IBillerProviderAdapter
{
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Aqua = "urn:paylink:aquaco:v1";

    public async Task<Result<BillerInquiryResult>> InquireAsync(
        BillerInquiryQuery query, CancellationToken cancellationToken)
    {
        if (query.Inputs?.Fields is not { } fields ||
            !fields.TryGetValue("accountNo", out var input) ||
            input is not { Kind: BillInputKind.String } ||
            string.IsNullOrWhiteSpace(input.Value.GetString()))
        {
            return Result<BillerInquiryResult>.Failure(ErrorCode.InvalidInput, query.CorrelationId);
        }

        try
        {
            var response = await SendAsync("GetBill", Element("GetBill",
                Element("AccountNo", input.Value.GetString()!)), cancellationToken);
            if (response is null)
            {
                return Result<BillerInquiryResult>.Failure(ErrorCode.BillerUnavailable, query.CorrelationId);
            }

            if (Read(response, "ResultCode") == "AQ-404")
            {
                return Result<BillerInquiryResult>.Failure(ErrorCode.NotFound, query.CorrelationId);
            }

            if (Read(response, "ResultCode") is not null)
            {
                return Result<BillerInquiryResult>.Failure(ErrorCode.TransientInfrastructureError,
                    query.CorrelationId);
            }

            var invoice = Read(response, "InvoiceNo");
            if (string.IsNullOrWhiteSpace(invoice) ||
                !TryReadAmount(Read(response, "DueAmount"), Read(response, "Currency"), out var principal))
            {
                return Result<BillerInquiryResult>.Failure(ErrorCode.TransientInfrastructureError,
                    query.CorrelationId);
            }

            return Result<BillerInquiryResult>.Success(
                new BillerInquiryResult(principal, invoice, ExpiresAtUtc: null), query.CorrelationId);
        }
        catch (XmlException)
        {
            return Result<BillerInquiryResult>.Failure(ErrorCode.TransientInfrastructureError,
                query.CorrelationId);
        }
        catch (Exception error) when (IsWireFailure(error, cancellationToken))
        {
            return Result<BillerInquiryResult>.Failure(ErrorCode.BillerUnavailable, query.CorrelationId);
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
        catch (Exception error) when (IsWireFailure(error, cancellationToken))
        {
            return BillerAvailabilityStatus.Unknown;
        }
    }

    public Task<OutcomeEvidence> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken) =>
        ObserveAsync("PayBill", Element("PayBill",
                Element("ClientTxnId", request.PaymentReference),
                Element("InvoiceNo", request.BillReference),
                Element("PaymentAmount", FormatAmount(request.Principal.Amount)),
                Element("Currency", request.Principal.Currency)),
            new QueryStatusQuery(request.PaymentReference, request.Service, null, request.Actor.CorrelationId),
            request.Principal, OutcomeSource.LiveResponse, cancellationToken);

    public Task<OutcomeEvidence> QueryStatusAsync(QueryStatusQuery query, Money? expectedPrincipal,
        CancellationToken cancellationToken) =>
        ObserveAsync("GetPaymentStatus", Element("GetPaymentStatus",
                Element("ClientTxnId", query.PaymentReference)),
            query, expectedPrincipal, OutcomeSource.StatusQuery, cancellationToken);

    private async Task<OutcomeEvidence> ObserveAsync(string operation, XElement body,
        QueryStatusQuery query, Money? expectedPrincipal, OutcomeSource source, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query.PaymentReference) || expectedPrincipal is null)
        {
            return Unknown(query, source, "UNVERIFIED_OUTCOME");
        }

        try
        {
            var response = await SendAsync(operation, body, cancellationToken);
            if (response is null || Read(response, "ClientTxnId") != query.PaymentReference)
            {
                return Unknown(query, source, "UNVERIFIED_OUTCOME");
            }

            var code = Read(response, "ResultCode");
            if (code == "AQ-404")
            {
                return Unknown(query, source, "REFERENCE_NOT_FOUND");
            }

            var amountField = code == "AQ-000" ? "PaidAmount" : "AttemptedAmount";
            if (!TryReadAmount(Read(response, amountField), Read(response, "Currency"), out var amount) ||
                amount != expectedPrincipal)
            {
                return Unknown(query, source, "UNVERIFIED_OUTCOME");
            }

            var providerReference = Read(response, "ProviderTxnId");
            if (query.OriginalExternalReference is { } original && providerReference != original)
            {
                return Unknown(query, source, "UNVERIFIED_OUTCOME");
            }

            return code switch
            {
                "AQ-000" when !string.IsNullOrWhiteSpace(providerReference) =>
                    Evidence(query, source, BillerOutcome.Confirmed, amount, providerReference, null),
                "AQ-102" when string.IsNullOrWhiteSpace(providerReference) =>
                    Evidence(query, source, BillerOutcome.Refused, amount, null, "ABOVE_BILL_AMOUNT"),
                _ => Unknown(query, source, "INCONCLUSIVE_RESPONSE")
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unknown(query, source,
                source == OutcomeSource.LiveResponse ? "INITIAL_TIMEOUT" : "STATUS_TIMEOUT");
        }
        catch (Exception error) when (IsWireFailure(error, cancellationToken))
        {
            return Unknown(query, source, "INCONCLUSIVE_RESPONSE");
        }
    }

    private async Task<XElement?> SendAsync(string operation, XElement body, CancellationToken cancellationToken)
    {
        var envelope = new XDocument(new XElement(Soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "s", Soap),
            new XAttribute(XNamespace.Xmlns + "a", Aqua),
            new XElement(Soap + "Body", body)));
        using var request = new HttpRequestMessage(HttpMethod.Post, "soap")
        {
            Content = new StringContent(envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml")
        };
        BillerRequestOptions.Mark(request, operation switch
        {
            "GetBill" => BillerRequestKind.Inquiry,
            "GetPaymentStatus" => BillerRequestKind.Status,
            _ => BillerRequestKind.Execution
        });
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"urn:paylink:aquaco:v1/{operation}\"");
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentType?.MediaType != "text/xml")
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 65_536
        });
        var document = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
        var soapBody = document.Root?.Name == Soap + "Envelope"
            ? document.Root.Element(Soap + "Body")
            : null;
        if (soapBody?.Elements().Count() != 1 ||
            soapBody.Element(Aqua + $"{operation}Response") is not { } operationResponse)
        {
            throw new XmlException("The AquaCo SOAP response has an unexpected body.");
        }

        return operationResponse;
    }

    private static XElement Element(string name, params object[] content) => new(Aqua + name, content);

    private static string? Read(XElement element, string name) => element.Element(Aqua + name)?.Value;

    private static OutcomeEvidence Evidence(QueryStatusQuery query, OutcomeSource source,
        BillerOutcome outcome, Money principal, string? providerReference, string? reason) =>
        new(Guid.NewGuid(), query.PaymentReference, query.Service, outcome, true, source,
            DateTimeOffset.UtcNow, principal, providerReference, reason, query.CorrelationId);

    private static OutcomeEvidence Unknown(QueryStatusQuery query, OutcomeSource source, string reason) =>
        new(Guid.NewGuid(), query.PaymentReference, query.Service, BillerOutcome.Unknown, false, source,
            DateTimeOffset.UtcNow, null, null, reason, query.CorrelationId);

    private static string FormatAmount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static bool TryReadAmount(string? text, string? currency, out Money money)
    {
        money = default;
        if (currency != "EGP" || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var amount) ||
            amount < 0 || text != FormatAmount(amount))
        {
            return false;
        }

        money = new Money(amount);
        return true;
    }

    private static bool IsWireFailure(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or IOException or XmlException or InvalidOperationException ||
        error is OperationCanceledException && !cancellationToken.IsCancellationRequested;
}
