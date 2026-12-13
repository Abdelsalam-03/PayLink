using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class TopUpNetAdapterTests
{
    private static readonly ServiceKey Service = new(Guid.NewGuid(), Guid.NewGuid());

    [Fact]
    public async Task Quote_then_acceptance_stays_pending_with_original_reference()
    {
        using var client = Client(async (request, ct) =>
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            if (request.RequestUri!.AbsolutePath == "/v1/quotes")
            {
                Assert.Contains("\"mobile\":\"01000000000\"", body);
                Assert.Contains("\"amount\":\"100.00\"", body);
                return Json(HttpStatusCode.OK,
                    """{"quoteRef":"TU-Q-1","amount":"100.00","currency":"EGP","expiresAtUtc":"2099-01-01T00:00:00Z"}""");
            }

            Assert.Equal("/v1/topups", request.RequestUri.AbsolutePath);
            Assert.Contains("\"clientRef\":\"PL-TU-1\"", body);
            Assert.Contains("\"quoteRef\":\"TU-Q-1\"", body);
            return Json(HttpStatusCode.Accepted,
                """{"clientRef":"PL-TU-1","providerRef":"TU-TX-1","status":"accepted","amount":"100.00","currency":"EGP"}""");
        });
        var adapter = new TopUpNetAdapter(client);
        var inquiry = await adapter.InquireAsync(new BillerInquiryQuery(Service, Inputs(), "tu-correlation"),
            CancellationToken.None);
        Assert.True(inquiry.IsSuccess);
        Assert.Equal("TU-Q-1", inquiry.Value?.BillReference);

        var evidence = await adapter.ExecuteAsync(Request(), CancellationToken.None);
        Assert.Equal(BillerOutcome.Accepted, evidence.Outcome);
        Assert.False(evidence.IsAuthoritative);
        Assert.Equal("PL-TU-1", evidence.PaymentReference);
        Assert.Equal("TU-TX-1", evidence.ExternalReference);
    }

    [Theory]
    [InlineData("success", null, BillerOutcome.Confirmed, true)]
    [InlineData("failed", "FINAL_NO_TOPUP", BillerOutcome.Refused, true)]
    [InlineData("failed", "TEMPORARY", BillerOutcome.Unknown, false)]
    [InlineData("accepted", null, BillerOutcome.Accepted, false)]
    public async Task Status_authority_requires_matching_recorded_terminal_result(
        string status, string? failureCode, BillerOutcome expected, bool authority)
    {
        using var client = Client((request, _) =>
        {
            Assert.Equal("/v1/topups/PL-TU-1", request.RequestUri?.AbsolutePath);
            return Task.FromResult(Json(HttpStatusCode.OK,
                JsonSerializer.Serialize(new
                {
                    clientRef = "PL-TU-1",
                    providerRef = "TU-TX-1",
                    status,
                    amount = "100.00",
                    currency = "EGP",
                    failureCode
                })));
        });
        var evidence = await new TopUpNetAdapter(client).QueryStatusAsync(
            new QueryStatusQuery("PL-TU-1", Service, "TU-TX-1", "tu-correlation"),
            new Money(100m), CancellationToken.None);
        Assert.Equal(expected, evidence.Outcome);
        Assert.Equal(authority, evidence.IsAuthoritative);
    }

    [Fact]
    public async Task Mismatched_amount_or_provider_reference_is_inconclusive()
    {
        using var client = Client((_, _) => Task.FromResult(Json(HttpStatusCode.OK,
            """{"clientRef":"PL-TU-1","providerRef":"TU-TX-OTHER","status":"success","amount":"100.00","currency":"EGP"}""")));
        var evidence = await new TopUpNetAdapter(client).QueryStatusAsync(
            new QueryStatusQuery("PL-TU-1", Service, "TU-TX-1", "tu-correlation"),
            new Money(100m), CancellationToken.None);
        Assert.Equal(BillerOutcome.Unknown, evidence.Outcome);
        Assert.False(evidence.IsAuthoritative);
    }

    internal static ExecutionRequest Request() => new("PL-TU-1", Service, "TU-Q-1", Inputs(),
        new Money(100m), new ActorContext(null, ActorRole.System, "tu-correlation",
            new ActorIdentity(Guid.NewGuid(), ActorRole.Customer)), Guid.NewGuid());

    private static ValidatedInputs Inputs() => new("1",
        ImmutableDictionary<string, BillInputValue>.Empty
            .Add("mobile", new(BillInputKind.String, JsonSerializer.SerializeToElement("01000000000")))
            .Add("amount", new(BillInputKind.Decimal, JsonSerializer.SerializeToElement(100m))));

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> action) =>
        new(new DelegateHandler(action)) { BaseAddress = new Uri("http://topupnet.test/") };

    private static HttpResponseMessage Json(HttpStatusCode code, string body) => new(code)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken,
        Task<HttpResponseMessage>> action) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => action(request, cancellationToken);
    }
}
