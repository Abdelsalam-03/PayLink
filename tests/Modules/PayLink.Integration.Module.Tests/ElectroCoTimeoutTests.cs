using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class ElectroCoTimeoutTests
{
    [Fact]
    public async Task Twelve_second_provider_response_exceeds_ten_second_initial_deadline()
    {
        var handler = new DelayedHandler();
        var service = new ServiceKey(Guid.NewGuid(), Guid.NewGuid());
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["PayLink:Integration:Billers:electroco:BillerId"] = service.BillerId.ToString(),
                ["PayLink:Integration:Billers:electroco:ServiceId"] = service.ServiceId.ToString(),
                ["PayLink:Integration:Billers:electroco:BaseUrl"] = "http://electroco.test/"
            }).Build());
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => handler));
        services.AddIntegrationModule();
        using var provider = services.BuildServiceProvider();
        Assert.Equal(TimeSpan.FromSeconds(10), provider.GetRequiredService<ElectroCoV1Configuration>().Timeout);
        var request = new ExecutionRequest("PL-HC2-COMPONENT", service,
            "EC-BILL-HC2", new ValidatedInputs("1", ImmutableDictionary<string, BillInputValue>.Empty
                .Add("meterNumber", new(BillInputKind.String, JsonSerializer.SerializeToElement("00001234")))),
            new Money(350m), new ActorContext(null, ActorRole.System, "hc2-component",
                new ActorIdentity(Guid.NewGuid(), ActorRole.Customer)), Guid.NewGuid());

        var evidence = await provider.GetRequiredService<ElectroCoV1Adapter>()
            .ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(BillerOutcome.Unknown, evidence.Outcome);
        Assert.False(evidence.IsAuthoritative);
        Assert.Equal("INITIAL_TIMEOUT", evidence.ReasonCode);
        Assert.Equal(1, handler.ExecutionSends);
    }

    private sealed class DelayedHandler : HttpMessageHandler
    {
        private int sends;
        internal int ExecutionSends => sends;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Interlocked.Increment(ref sends);
            await Task.Delay(TimeSpan.FromSeconds(12), cancellationToken);
            return new(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"paymentRef":"PL-HC2-COMPONENT","receiptRef":"EC-R-HC2","status":"PAID","amount":"350.00","currency":"EGP"}""")
            };
        }
    }
}
