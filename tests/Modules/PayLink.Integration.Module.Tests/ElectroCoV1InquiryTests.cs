using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Testing.Fixtures;

namespace PayLink.Integration.Module.Tests;

public sealed class ElectroCoV1InquiryTests
{
    [Fact]
    public async Task Inquiry_maps_the_meter_bill_to_canonical_egp()
    {
        const string meterNumber = "0012345678";
        const string correlationId = "electroco-v1-inquiry";
        var schema = ContractFixtures.MeterInputSchema();
        var inputs = new ValidatedInputs(schema.Version, ImmutableDictionary<string, BillInputValue>.Empty
            .Add("meterNumber", new BillInputValue(BillInputKind.String, JsonSerializer.SerializeToElement(meterNumber))));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PayLink:Integration:Billers:electroco:BillerId"] = schema.Service.BillerId.ToString("D"),
            ["PayLink:Integration:Billers:electroco:ServiceId"] = schema.Service.ServiceId.ToString("D"),
            ["PayLink:Integration:Billers:electroco:BaseUrl"] = "http://electroco.test/"
        }).Build();

        var reply = new ElectroCoV1Reply();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => reply));
        services.AddIntegrationModule();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var integration = scope.ServiceProvider.GetService<IBillerIntegrationApi>();
        Assert.True(integration is not null,
            "ElectroCo v1 inquiry is unavailable: AddIntegrationModule did not register IBillerIntegrationApi.");

        var result = await integration.InquireAsync(new BillerInquiryQuery(schema.Service, inputs, correlationId));

        Assert.True(result.IsSuccess, $"Expected a bill for meter {meterNumber}, got {result.Error}.");
        var bill = Assert.IsType<BillerInquiryResult>(result.Value);
        Assert.Equal(new Money(350.00m), bill.Principal);
        Assert.Equal("EC-BILL-2047", bill.BillReference);
        Assert.Null(bill.ExpiresAtUtc);
        Assert.Equal(correlationId, result.CorrelationId);
        Assert.Equal(1, reply.RequestCount);
    }

    private sealed class ElectroCoV1Reply : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("http://electroco.test/v1/bills/0012345678", request.RequestUri?.AbsoluteUri);
            const string body = """{"billRef":"EC-BILL-2047","amount":"350.00","currency":"EGP"}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
