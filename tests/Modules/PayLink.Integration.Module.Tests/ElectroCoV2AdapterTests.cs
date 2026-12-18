using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class ElectroCoV2AdapterTests
{
    private const string Key = "local-electroco-v2-fixture-key";
    private const string Reference = "PL-EX-0001";
    private const string Invoice = "EC-BILL-2047";
    private const long Timestamp = 1797501600;
    private static readonly ServiceKey Service = new(Guid.NewGuid(), Guid.NewGuid());
    private static readonly ValidatedInputs Inputs = new("1", ImmutableDictionary<string, BillInputValue>.Empty
        .Add("meterNumber", new BillInputValue(BillInputKind.String,
            JsonSerializer.SerializeToElement("0012345678"))));

    [Fact]
    public async Task Inquiry_maps_renamed_integer_piasters_to_canonical_egp_and_signs_get()
    {
        using var client = Client(async (request, _) =>
        {
            Assert.Equal("/v2/invoices/0012345678", request.RequestUri?.AbsolutePath);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(Timestamp.ToString(), request.Headers.GetValues("X-ElectroCo-Timestamp").Single());
            Assert.Equal("2bd735b6898090c41cfae8ede235ea09f8762b6e1bd0511ce86d315829e6432d",
                request.Headers.GetValues("X-ElectroCo-Signature").Single());
            await Task.CompletedTask;
            return Json(HttpStatusCode.OK,
                """{"invoiceId":"EC-BILL-2047","duePiasters":35250,"currency":"EGP"}""");
        });

        var result = await Adapter(client).InquireAsync(new BillerInquiryQuery(Service, Inputs, "v2-inquiry"),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(new Money(352.50m), result.Value?.Principal);
        Assert.Equal(Invoice, result.Value?.BillReference);
    }

    [Fact]
    public async Task Execution_serializes_exact_integer_piasters_and_signs_the_actual_json_bytes()
    {
        using var client = Client(async (request, cancellationToken) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v2/charges", request.RequestUri?.AbsolutePath);
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.Equal(
                """{"clientTxnId":"PL-EX-0001","invoiceId":"EC-BILL-2047","chargePiasters":35250,"currency":"EGP"}""",
                body);
            Assert.Equal("6d72314ae9fc01979e7c9dff2b391d58bb8d338d6ea7c3c584792fa0e8bc54d5",
                request.Headers.GetValues("X-ElectroCo-Signature").Single());
            return Json(HttpStatusCode.OK,
                """{"clientTxnId":"PL-EX-0001","providerTxnId":"EC-R-1","state":"SETTLED","chargedPiasters":35250,"currency":"EGP"}""");
        });

        var evidence = await Adapter(client).ExecuteAsync(Execution(new Money(352.50m)),
            CancellationToken.None);

        Assert.Equal(BillerOutcome.Confirmed, evidence.Outcome);
        Assert.True(evidence.IsAuthoritative);
        Assert.Equal(new Money(352.50m), evidence.Principal);
        Assert.Equal(Reference, evidence.PaymentReference);
    }

    [Fact]
    public async Task Invalid_precision_is_rejected_before_any_execution_send()
    {
        var sends = 0;
        using var client = Client((_, _) =>
        {
            sends++;
            throw new InvalidOperationException("Execution should have been rejected locally.");
        });

        var evidence = await Adapter(client).ExecuteAsync(Execution(new Money(352.501m)),
            CancellationToken.None);

        Assert.Equal(BillerOutcome.Unknown, evidence.Outcome);
        Assert.False(evidence.IsAuthoritative);
        Assert.Equal("INVALID_EXECUTION_REQUEST", evidence.ReasonCode);
        Assert.Equal(0, sends);
    }

    [Theory]
    [InlineData(35250L, BillerOutcome.Confirmed)]
    [InlineData(35251L, BillerOutcome.Unknown)]
    public async Task Status_requires_matching_piasters_and_original_reference(long charged,
        BillerOutcome expected)
    {
        using var client = Client((request, _) =>
        {
            Assert.Equal("/v2/charges/PL-EX-0001", request.RequestUri?.AbsolutePath);
            Assert.Single(request.Headers.GetValues("X-ElectroCo-Signature"));
            return Task.FromResult(Json(HttpStatusCode.OK,
                $$"""{"clientTxnId":"PL-EX-0001","providerTxnId":"EC-R-1","state":"SETTLED","chargedPiasters":{{charged}},"currency":"EGP"}"""));
        });

        var evidence = await Adapter(client).QueryStatusAsync(new QueryStatusQuery(Reference, Service,
            "EC-R-1", "v2-status"), new Money(352.50m), CancellationToken.None);

        Assert.Equal(expected, evidence.Outcome);
        Assert.Equal(expected == BillerOutcome.Confirmed, evidence.IsAuthoritative);
    }

    [Fact]
    public async Task Probe_is_signed_and_final_refusal_still_has_authority()
    {
        var paths = new List<string>();
        using var client = Client((request, _) =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            Assert.Single(request.Headers.GetValues("X-ElectroCo-Signature"));
            return Task.FromResult(request.RequestUri.AbsolutePath == "/health"
                ? Json(HttpStatusCode.OK, "{}")
                : Json(HttpStatusCode.UnprocessableEntity,
                    """{"clientTxnId":"PL-EX-0001","state":"REJECTED_FINAL","chargedPiasters":35250,"currency":"EGP","declineCode":"DECLINED"}"""));
        });
        var adapter = Adapter(client);

        Assert.Equal(BillerAvailabilityStatus.Available, await adapter.ProbeAsync(CancellationToken.None));
        var refusal = await adapter.ExecuteAsync(Execution(new Money(352.50m)), CancellationToken.None);

        Assert.Equal(new[] { "/health", "/v2/charges" }, paths);
        Assert.Equal(BillerOutcome.Refused, refusal.Outcome);
        Assert.True(refusal.IsAuthoritative);
        Assert.Equal("BILLER_REFUSED", refusal.ReasonCode);
    }

    [Theory]
    [InlineData("2", null)]
    [InlineData("3", Key)]
    public void Configuration_rejects_missing_v2_secret_or_unknown_version(string version, string? key)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PayLink:Integration:Billers:electroco:BillerId"] = Service.BillerId.ToString(),
            ["PayLink:Integration:Billers:electroco:ServiceId"] = Service.ServiceId.ToString(),
            ["PayLink:Integration:Billers:electroco:BaseUrl"] = "http://electroco.test/",
            ["PayLink:Integration:Billers:electroco:ApiVersion"] = version,
            ["PayLink:Integration:Billers:electroco:SigningKey"] = key
        }).Build();

        Assert.Throws<InvalidOperationException>(() => ElectroCoV1Configuration.Read(configuration));
    }

    private static ElectroCoV2Adapter Adapter(HttpClient client) => new(client,
        new ElectroCoV1Configuration(Service, client.BaseAddress, TimeSpan.FromSeconds(10), 2, Key),
        new FixedClock());

    private static ExecutionRequest Execution(Money principal) => new(Reference, Service, Invoice, Inputs,
        principal, new ActorContext(null, ActorRole.System, "v2-execution"), Guid.NewGuid());

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new ReplyHandler(send)) { BaseAddress = new Uri("http://electroco.test/") };

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.FromUnixTimeSeconds(Timestamp);
    }

    private sealed class ReplyHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
