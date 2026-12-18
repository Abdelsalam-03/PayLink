using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Integration;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

internal sealed class TestCoFactAttribute : FactAttribute
{
    public TestCoFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYLINK_HC8_TESTCO_URL")))
            Skip = "Run tests/Fixtures/Run-HC8TestCo.ps1 for the live TestCo fixture.";
    }
}

public sealed class Hc8TestCoTests
{
    [TestCoFact]
    public async Task Hc8_testco_addition_uses_only_integration_configuration_and_reused_wire_adapter()
    {
        var service = new ServiceKey(Guid.Parse("eb911bd4-d88d-4cf8-bef9-9ed2dc63bc01"),
            Guid.Parse("eb911bd4-d88d-4cf8-bef9-9ed2dc63bc02"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PayLink:Integration:Billers:testco:BillerId"] = service.BillerId.ToString(),
            ["PayLink:Integration:Billers:testco:ServiceId"] = service.ServiceId.ToString(),
            ["PayLink:Integration:Billers:testco:BaseUrl"] =
                Environment.GetEnvironmentVariable("PAYLINK_HC8_TESTCO_URL")
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddIntegrationModule();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var api = scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>();
        var registry = scope.ServiceProvider.GetRequiredService<BillerAdapterRegistry>();
        var selected = registry.ForService(service);
        Assert.IsType<TestCoAdapter>(selected?.Adapter);
        Assert.Same(selected, registry.ForBiller(service.BillerId));
        Assert.Equal(BillerCallbackMode.None, selected!.CallbackMode);

        var capabilities = await api.GetCapabilitiesAsync(new GetCapabilitiesQuery(service));
        Assert.True(capabilities.Value?.IsRegistered);
        var availability = await api.GetAvailabilityAsync(new GetAvailabilityQuery(service.BillerId));
        Assert.Equal(BillerAvailabilityStatus.Available, availability.Value?.Status);
        var inputs = new ValidatedInputs("1", ImmutableDictionary<string, BillInputValue>.Empty.Add(
            "meterNumber", new BillInputValue(BillInputKind.String,
                JsonSerializer.SerializeToElement("0088776655"))));
        var inquiry = await api.InquireAsync(new BillerInquiryQuery(service, inputs, "hc8-inquiry"));
        Assert.True(inquiry.IsSuccess);
        Assert.Equal(new Money(42.50m), inquiry.Value?.Principal);
        Assert.Equal("TC-BILL-881", inquiry.Value?.BillReference);

        var request = new ExecutionRequest("PL-HC8-TESTCO-001", service, "TC-BILL-881", inputs,
            new Money(42.50m), new ActorContext(null, ActorRole.System, "hc8-execution",
                new ActorIdentity(Guid.NewGuid(), ActorRole.Customer)), Guid.NewGuid());
        var execution = await selected.Adapter.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(BillerOutcome.Confirmed, execution.Outcome);
        Assert.True(execution.IsAuthoritative);
        Assert.Equal(request.PaymentReference, execution.PaymentReference);
        var status = await selected.Adapter.QueryStatusAsync(new QueryStatusQuery(
            request.PaymentReference, service, null, "hc8-status"), request.Principal, CancellationToken.None);
        Assert.Equal(BillerOutcome.Confirmed, status.Outcome);
        Assert.Equal(request.PaymentReference, status.PaymentReference);
    }
}
