using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Catalog.Contracts.DTOs;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;
using PayLink.Testing.Fixtures;

namespace PayLink.Integration.Module.Tests;

public sealed class ElectroCoV1AdapterTests
{
    private const string PaymentReference = "PL-EX-0001";
    private const string BillReference = "EC-BILL-2047";
    private const string CorrelationId = "electroco-v1-fixture";
    private static readonly InputSchema Meter = ContractFixtures.MeterInputSchema();
    private static readonly ValidatedInputs MeterInputs = new(Meter.Version,
        ImmutableDictionary<string, BillInputValue>.Empty.Add("meterNumber",
            new BillInputValue(BillInputKind.String, JsonSerializer.SerializeToElement("0012345678"))));

    [Theory]
    [InlineData("350.001", "EGP")]
    [InlineData("350,00", "EGP")]
    [InlineData("350.00", "USD")]
    public async Task Inquiry_rejects_invalid_wire_money(string amount, string currency)
    {
        var body = $$"""{"billRef":"EC-BILL-2047","amount":"{{amount}}","currency":"{{currency}}"}""";
        using var client = CreateClient((_, _) => Task.FromResult(Json(HttpStatusCode.OK, body)));

        var result = await new ElectroCoV1Adapter(client).InquireAsync(
            new BillerInquiryQuery(Meter.Service, MeterInputs, CorrelationId), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Final_refusal_preserves_the_exact_attempted_principal()
    {
        using var client = CreateClient(async (request, cancellationToken) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/payments", request.RequestUri?.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal(PaymentReference, body.RootElement.GetProperty("paymentRef").GetString());
            Assert.Equal(BillReference, body.RootElement.GetProperty("billRef").GetString());
            Assert.Equal("350.01", body.RootElement.GetProperty("amount").GetString());
            Assert.Equal("EGP", body.RootElement.GetProperty("currency").GetString());

            return Json(HttpStatusCode.UnprocessableEntity,
                """
                {"paymentRef":"PL-EX-0001","status":"REFUSED_FINAL","amount":"350.01","currency":"EGP","reasonCode":"DECLINED"}
                """);
        });
        var principal = new Money(350.01m);

        var evidence = await new ElectroCoV1Adapter(client).ExecuteAsync(Execution(principal), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, evidence.Outcome);
        Assert.True(evidence.IsAuthoritative);
        Assert.Equal(OutcomeSource.LiveResponse, evidence.Source);
        Assert.Equal(principal, evidence.Principal);
        Assert.Equal(PaymentReference, evidence.PaymentReference);
        Assert.Equal("BILLER_REFUSED", evidence.ReasonCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, """{"paymentRef":"PL-EX-0001","status":"NOT_FOUND"}""")]
    [InlineData(HttpStatusCode.OK,
        """{"paymentRef":"PL-OTHER","receiptRef":"R-1","status":"PAID","amount":"350.00","currency":"EGP"}""")]
    [InlineData(HttpStatusCode.OK,
        """{"paymentRef":"PL-EX-0001","receiptRef":"R-1","status":"PAID","amount":"350.01","currency":"EGP"}""")]
    [InlineData(HttpStatusCode.OK,
        """{"paymentRef":"PL-EX-0001","status":"REFUSED_FINAL","amount":"350.00","currency":"EGP"}""")]
    public async Task Unverified_status_is_inconclusive(HttpStatusCode responseStatus, string body)
    {
        using var client = CreateClient((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/v1/payments/PL-EX-0001", request.RequestUri?.AbsolutePath);
            return Task.FromResult(Json(responseStatus, body));
        });

        var evidence = await new ElectroCoV1Adapter(client).QueryStatusAsync(
            StatusQuery(), new Money(350.00m), CancellationToken.None);

        Assert.Equal(BillerOutcome.Unknown, evidence.Outcome);
        Assert.False(evidence.IsAuthoritative);
        Assert.Equal(OutcomeSource.StatusQuery, evidence.Source);
        Assert.Equal(PaymentReference, evidence.PaymentReference);
    }

    [Theory]
    [InlineData(true, BillerOutcome.Confirmed)]
    [InlineData(false, BillerOutcome.Unknown)]
    public async Task Paid_status_requires_the_expected_principal(bool hasExpectedPrincipal, BillerOutcome expected)
    {
        using var client = CreateClient((_, _) => Task.FromResult(Json(HttpStatusCode.OK,
            """{"paymentRef":"PL-EX-0001","receiptRef":"R-1","status":"PAID","amount":"350.00","currency":"EGP"}""")));
        Money? principal = hasExpectedPrincipal ? new Money(350.00m) : null;

        var evidence = await new ElectroCoV1Adapter(client).QueryStatusAsync(
            StatusQuery(), principal, CancellationToken.None);

        Assert.Equal(expected, evidence.Outcome);
        Assert.Equal(hasExpectedPrincipal, evidence.IsAuthoritative);
    }

    [Theory]
    [InlineData(true, OutcomeSource.LiveResponse, "INITIAL_TIMEOUT")]
    [InlineData(false, OutcomeSource.StatusQuery, "STATUS_TIMEOUT")]
    public async Task Provider_timeout_has_no_authority(bool executing, OutcomeSource source, string reason)
    {
        using var client = CreateClient((_, _) =>
            Task.FromException<HttpResponseMessage>(new TaskCanceledException("The provider response timed out.")));
        var adapter = new ElectroCoV1Adapter(client);
        var principal = new Money(350.00m);

        var evidence = executing
            ? await adapter.ExecuteAsync(Execution(principal), CancellationToken.None)
            : await adapter.QueryStatusAsync(StatusQuery(), principal, CancellationToken.None);

        Assert.Equal(BillerOutcome.Unknown, evidence.Outcome);
        Assert.False(evidence.IsAuthoritative);
        Assert.Equal(source, evidence.Source);
        Assert.Equal(reason, evidence.ReasonCode);
        Assert.Equal(PaymentReference, evidence.PaymentReference);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, BillerAvailabilityStatus.Available)]
    [InlineData(HttpStatusCode.ServiceUnavailable, BillerAvailabilityStatus.Unavailable)]
    public async Task Registered_service_exposes_capabilities_and_health(
        HttpStatusCode healthStatus, BillerAvailabilityStatus expectedAvailability)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["PayLink:Integration:Billers:electroco:BillerId"] = Meter.Service.BillerId.ToString("D"),
                ["PayLink:Integration:Billers:electroco:ServiceId"] = Meter.Service.ServiceId.ToString("D"),
                ["PayLink:Integration:Billers:electroco:BaseUrl"] = "http://electroco.test/"
            }).Build());
        services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(() =>
            new ElectroCoHandler((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/health", request.RequestUri?.AbsolutePath);
                return Task.FromResult(Json(healthStatus, "{}"));
            })));
        services.AddIntegrationModule();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var api = scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>();

        var capabilities = await api.GetCapabilitiesAsync(new GetCapabilitiesQuery(Meter.Service));
        var availability = await api.GetAvailabilityAsync(new GetAvailabilityQuery(Meter.Service.BillerId));

        Assert.True(capabilities.IsSuccess);
        Assert.Equal(new IntegrationCapabilities(true, true, true, BillerCallbackMode.None), capabilities.Value);
        Assert.True(availability.IsSuccess);
        Assert.Equal(expectedAvailability, Assert.IsType<Availability>(availability.Value).Status);
    }

    private static ExecutionRequest Execution(Money principal) =>
        new(PaymentReference, Meter.Service, BillReference, MeterInputs, principal,
            new ActorContext(null, ActorRole.System, CorrelationId), Guid.NewGuid());

    private static QueryStatusQuery StatusQuery() => new(PaymentReference, Meter.Service, null, CorrelationId);

    private static HttpClient CreateClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new ElectroCoHandler(send)) { BaseAddress = new Uri("http://electroco.test/") };

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class ElectroCoHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

}
