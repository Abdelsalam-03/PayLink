using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Queries;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class BillerAdapterRegistryTests
{
    [Fact]
    public async Task Configured_services_select_their_own_adapter_policy_and_callback_mode()
    {
        var electro = new ServiceKey(Guid.NewGuid(), Guid.NewGuid());
        var aqua = new ServiceKey(Guid.NewGuid(), Guid.NewGuid());
        var topup = new ServiceKey(Guid.NewGuid(), Guid.NewGuid());
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PayLink:Integration:Billers:electroco:BillerId"] = electro.BillerId.ToString(),
            ["PayLink:Integration:Billers:electroco:ServiceId"] = electro.ServiceId.ToString(),
            ["PayLink:Integration:Billers:electroco:BaseUrl"] = "http://electro.test/",
            ["PayLink:Integration:Billers:aquaco:BillerId"] = aqua.BillerId.ToString(),
            ["PayLink:Integration:Billers:aquaco:ServiceId"] = aqua.ServiceId.ToString(),
            ["PayLink:Integration:Billers:aquaco:BaseUrl"] = "http://aqua.test/",
            ["PayLink:Integration:Billers:topupnet:BillerId"] = topup.BillerId.ToString(),
            ["PayLink:Integration:Billers:topupnet:ServiceId"] = topup.ServiceId.ToString(),
            ["PayLink:Integration:Billers:topupnet:BaseUrl"] = "http://topup.test/",
            ["PayLink:Integration:Billers:topupnet:CallbackSecret"] = "local-registry-test-secret",
            ["PayLink:Integration:Billers:topupnet:ConfirmationDeadlineMilliseconds"] = "700000"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddIntegrationModule();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<BillerAdapterRegistry>();
        var api = scope.ServiceProvider.GetRequiredService<IBillerIntegrationApi>();

        Assert.IsType<ElectroCoV1Adapter>(registry.ForService(electro)!.Adapter);
        Assert.IsType<AquaCoAdapter>(registry.ForService(aqua)!.Adapter);
        Assert.IsType<TopUpNetAdapter>(registry.ForService(topup)!.Adapter);
        Assert.Equal(BillerCallbackMode.None, registry.ForService(electro)!.CallbackMode);
        Assert.Equal(BillerCallbackMode.None, registry.ForService(aqua)!.CallbackMode);
        Assert.Equal(BillerCallbackMode.Asynchronous, registry.ForService(topup)!.CallbackMode);
        Assert.Equal(TimeSpan.FromMilliseconds(700000), registry.ForService(topup)!.ConfirmationDeadline);
        Assert.Null(registry.ForService(electro)!.ConfirmationDeadline);
        Assert.Same(registry.ForService(aqua), registry.ForBiller(aqua.BillerId));
        Assert.NotSame(registry.ForService(electro)!.Isolation, registry.ForService(aqua)!.Isolation);

        var unknown = new ServiceKey(Guid.NewGuid(), Guid.NewGuid());
        Assert.Null(registry.ForService(unknown));
        Assert.Null(registry.ForBiller(unknown.BillerId));
        var capabilities = await api.GetCapabilitiesAsync(new GetCapabilitiesQuery(unknown));
        Assert.False(capabilities.Value?.IsRegistered);
        Assert.Equal(BillerCallbackMode.None, capabilities.Value?.CallbackMode);
        var availability = await api.GetAvailabilityAsync(new GetAvailabilityQuery(unknown.BillerId));
        Assert.Equal(BillerAvailabilityStatus.Unavailable, availability.Value?.Status);
    }
}
