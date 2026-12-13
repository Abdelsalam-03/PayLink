using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class AquaCoAdapterTests
{
    internal static readonly ServiceKey Service = new(
        Guid.Parse("11e35708-f3d5-405c-b57b-0e28cf077801"),
        Guid.Parse("57d348a9-653d-4ab2-9542-f88e3e378771"));
    private const string Reference = "PL-AQ-HC3-0001";
    private const string Correlation = "aquaco-hc3-test";

    [Fact]
    public async Task Inquiry_uses_soap_action_and_maps_water_invoice()
    {
        var sends = 0;
        using var client = Client(async (request, ct) =>
        {
            sends++;
            await CheckRequest(request, "GetBill", ct);
            var body = await request.Content!.ReadAsStringAsync(ct);
            Assert.Contains("<a:AccountNo>00004127</a:AccountNo>", body);
            return Xml(HttpStatusCode.OK, Response("GetBill",
                "<a:InvoiceNo>AQ-INV-520</a:InvoiceNo><a:DueAmount>150.00</a:DueAmount><a:Currency>EGP</a:Currency>"));
        });

        var result = await new AquaCoAdapter(client).InquireAsync(
            new BillerInquiryQuery(Service, Inputs(), Correlation), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(new Money(150m), result.Value?.Principal);
        Assert.Equal("AQ-INV-520", result.Value?.BillReference);
        Assert.Equal(Correlation, result.CorrelationId);
        Assert.Equal(1, sends);
    }

    [Fact]
    public async Task Above_bill_refusal_is_authoritative_only_for_matching_attempt()
    {
        using var client = Client(async (request, ct) =>
        {
            await CheckRequest(request, "PayBill", ct);
            var body = XDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Contains(body.Descendants(), element =>
                element.Name.LocalName == "ClientTxnId" && element.Value == Reference);
            Assert.Contains(body.Descendants(), element =>
                element.Name.LocalName == "PaymentAmount" && element.Value == "150.00");
            return Xml(HttpStatusCode.OK, Response("PayBill",
                $"<a:ClientTxnId>{Reference}</a:ClientTxnId><a:ResultCode>AQ-102</a:ResultCode>" +
                "<a:AttemptedAmount>150.00</a:AttemptedAmount><a:Currency>EGP</a:Currency>" +
                "<a:CurrentDueAmount>125.00</a:CurrentDueAmount>"));
        });

        var evidence = await new AquaCoAdapter(client).ExecuteAsync(Execution(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, evidence.Outcome);
        Assert.True(evidence.IsAuthoritative);
        Assert.Equal(new Money(150m), evidence.Principal);
        Assert.Equal(Reference, evidence.PaymentReference);
        Assert.Equal("ABOVE_BILL_AMOUNT", evidence.ReasonCode);
    }

    [Theory]
    [InlineData("AQ-000", "149.99", "AQ-TXN-1", BillerOutcome.Unknown)]
    [InlineData("AQ-000", "150.00", null, BillerOutcome.Unknown)]
    [InlineData("AQ-000", "150.00", "AQ-TXN-1", BillerOutcome.Confirmed)]
    [InlineData("AQ-777", "150.00", null, BillerOutcome.Unknown)]
    public async Task Status_requires_matching_amount_and_a_known_terminal_code(
        string code, string amount, string? providerReference, BillerOutcome expected)
    {
        using var client = Client(async (request, ct) =>
        {
            await CheckRequest(request, "GetPaymentStatus", ct);
            return Xml(HttpStatusCode.OK, Response("GetPaymentStatus",
                $"<a:ClientTxnId>{Reference}</a:ClientTxnId><a:ResultCode>{code}</a:ResultCode>" +
                $"<a:{(code == "AQ-000" ? "PaidAmount" : "AttemptedAmount")}>{amount}</a:{(code == "AQ-000" ? "PaidAmount" : "AttemptedAmount")}>" +
                "<a:Currency>EGP</a:Currency>" +
                (providerReference is null ? "" : $"<a:ProviderTxnId>{providerReference}</a:ProviderTxnId>")));
        });

        var evidence = await new AquaCoAdapter(client).QueryStatusAsync(
            Status(), new Money(150m), CancellationToken.None);

        Assert.Equal(expected, evidence.Outcome);
        Assert.Equal(expected == BillerOutcome.Confirmed, evidence.IsAuthoritative);
    }

    [Theory]
    [InlineData("<not-xml", HttpStatusCode.OK)]
    [InlineData("<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><s:Fault /></s:Body></s:Envelope>", HttpStatusCode.OK)]
    [InlineData("<error />", HttpStatusCode.InternalServerError)]
    public async Task Malformed_or_generic_fault_never_refuses_payment(string body, HttpStatusCode status)
    {
        using var client = Client((_, _) => Task.FromResult(Xml(status, body)));
        var evidence = await new AquaCoAdapter(client).ExecuteAsync(Execution(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Unknown, evidence.Outcome);
        Assert.False(evidence.IsAuthoritative);
    }

    [Fact]
    public async Task Malformed_inquiry_xml_is_a_transient_infrastructure_error()
    {
        using var client = Client((_, _) => Task.FromResult(Xml(HttpStatusCode.OK, "<not-xml")));

        var result = await new AquaCoAdapter(client).InquireAsync(
            new BillerInquiryQuery(Service, Inputs(), Correlation), CancellationToken.None);

        Assert.Equal(ErrorCode.TransientInfrastructureError, result.Error);
    }

    [Fact]
    public async Task Temporarily_missing_reference_and_mismatched_ref_are_inconclusive()
    {
        using var missingClient = Client((_, _) => Task.FromResult(Xml(HttpStatusCode.OK,
            Response("GetPaymentStatus",
                $"<a:ClientTxnId>{Reference}</a:ClientTxnId><a:ResultCode>AQ-404</a:ResultCode>"))));
        using var mismatchClient = Client((_, _) => Task.FromResult(Xml(HttpStatusCode.OK,
            Response("PayBill",
                "<a:ClientTxnId>PL-OTHER</a:ClientTxnId><a:ResultCode>AQ-102</a:ResultCode>" +
                "<a:AttemptedAmount>150.00</a:AttemptedAmount><a:Currency>EGP</a:Currency>"))));

        var missing = await new AquaCoAdapter(missingClient).QueryStatusAsync(
            Status(), new Money(150m), CancellationToken.None);
        var mismatch = await new AquaCoAdapter(mismatchClient).ExecuteAsync(Execution(), CancellationToken.None);

        Assert.Equal("REFERENCE_NOT_FOUND", missing.ReasonCode);
        Assert.Equal(BillerOutcome.Unknown, missing.Outcome);
        Assert.Equal(BillerOutcome.Unknown, mismatch.Outcome);
        Assert.False(mismatch.IsAuthoritative);
    }

    [Fact]
    public async Task Controlled_two_second_response_remains_a_normal_confirmation()
    {
        using var client = Client(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            return Xml(HttpStatusCode.OK, Response("PayBill",
                $"<a:ClientTxnId>{Reference}</a:ClientTxnId><a:ResultCode>AQ-000</a:ResultCode>" +
                "<a:PaidAmount>150.00</a:PaidAmount><a:Currency>EGP</a:Currency>" +
                "<a:ProviderTxnId>AQ-TXN-1</a:ProviderTxnId>"));
        });
        var watch = Stopwatch.StartNew();

        var evidence = await new AquaCoAdapter(client).ExecuteAsync(Execution(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Confirmed, evidence.Outcome);
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(1.9));
    }

    [Fact]
    public async Task Public_capability_and_inquiry_route_to_aquaco()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["PayLink:Integration:Billers:aquaco:BillerId"] = Service.BillerId.ToString("D"),
                ["PayLink:Integration:Billers:aquaco:ServiceId"] = Service.ServiceId.ToString("D"),
                ["PayLink:Integration:Billers:aquaco:BaseUrl"] = "http://aquaco.test/"
            }).Build());
        services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(() =>
            new ReplyHandler((_, _) => Task.FromResult(Xml(HttpStatusCode.OK, Response("GetBill",
                "<a:InvoiceNo>AQ-INV-520</a:InvoiceNo><a:DueAmount>150.00</a:DueAmount><a:Currency>EGP</a:Currency>"))))));
        services.AddIntegrationModule();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var api = scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>();

        var capability = await api.GetCapabilitiesAsync(new GetCapabilitiesQuery(Service));
        var bill = await api.InquireAsync(new BillerInquiryQuery(Service, Inputs(), Correlation));

        Assert.True(capability.Value?.IsRegistered);
        Assert.Equal(new Money(150m), bill.Value?.Principal);
    }

    [Fact]
    public void One_biller_id_cannot_route_to_both_protocols()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["PayLink:Integration:Billers:electroco:BillerId"] = Service.BillerId.ToString("D"),
                ["PayLink:Integration:Billers:electroco:ServiceId"] = Guid.NewGuid().ToString("D"),
                ["PayLink:Integration:Billers:electroco:BaseUrl"] = "http://electroco.test/",
                ["PayLink:Integration:Billers:aquaco:BillerId"] = Service.BillerId.ToString("D"),
                ["PayLink:Integration:Billers:aquaco:ServiceId"] = Service.ServiceId.ToString("D"),
                ["PayLink:Integration:Billers:aquaco:BaseUrl"] = "http://aquaco.test/"
            }).Build());
        services.AddIntegrationModule();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Throws<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>());
    }

    internal static ValidatedInputs Inputs() => new("1",
        ImmutableDictionary<string, BillInputValue>.Empty.Add("accountNo",
            new BillInputValue(BillInputKind.String, JsonSerializer.SerializeToElement("00004127"))));

    internal static ExecutionRequest Execution() => new(Reference, Service, "AQ-INV-520", Inputs(),
        new Money(150m), new ActorContext(null, ActorRole.System, Correlation,
            new ActorIdentity(Guid.NewGuid(), ActorRole.Customer)), Guid.NewGuid());

    internal static QueryStatusQuery Status() => new(Reference, Service, null, Correlation);

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) =>
        new(new ReplyHandler(reply)) { BaseAddress = new Uri("http://aquaco.test/"), Timeout = TimeSpan.FromSeconds(6) };

    private static async Task CheckRequest(HttpRequestMessage request, string operation, CancellationToken ct)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/soap", request.RequestUri?.AbsolutePath);
        Assert.Equal("text/xml", request.Content?.Headers.ContentType?.MediaType);
        Assert.Equal($"\"urn:paylink:aquaco:v1/{operation}\"",
            Assert.Single(request.Headers.GetValues("SOAPAction")));
        var xml = await request.Content!.ReadAsStringAsync(ct);
        Assert.Contains("http://schemas.xmlsoap.org/soap/envelope/", xml);
    }

    private static HttpResponseMessage Xml(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };

    private static string Response(string operation, string fields) =>
        $"""
        <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:a="urn:paylink:aquaco:v1"><s:Body><a:{operation}Response>{fields}</a:{operation}Response></s:Body></s:Envelope>
        """;

    private sealed class ReplyHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => reply(request, cancellationToken);
    }
}
