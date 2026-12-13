using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Integration.Application;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration;

public static class ModuleRegistration
{
    public static IServiceCollection AddIntegrationModule(this IServiceCollection services)
    {
        services.AddPayLinkMigration("integration", 1, IntegrationMigration.Sql);
        services.AddScoped<ExecutionRepository>();
        services.AddScoped<IBillerExecutionApi, BillerExecutionApi>();
        services.AddSingleton(provider => ElectroCoV1Configuration.Read(provider.GetService<IConfiguration>()));
        services.AddSingleton(provider =>
        {
            var aqua = AquaCoConfiguration.Read(provider.GetService<IConfiguration>());
            var electro = provider.GetRequiredService<ElectroCoV1Configuration>();
            if (aqua.Service is { } aquaService && electro.Service?.BillerId == aquaService.BillerId)
            {
                throw new InvalidOperationException("A biller ID cannot select both ElectroCo and AquaCo.");
            }

            return aqua;
        });
        services.AddHttpClient<ElectroCoV1Adapter>((provider, client) =>
        {
            var configuration = provider.GetRequiredService<ElectroCoV1Configuration>();
            client.BaseAddress = configuration.BaseAddress;
            client.Timeout = configuration.Timeout;
        }).ConfigurePrimaryHttpMessageHandler((handler, _) =>
        {
            if (handler is SocketsHttpHandler sockets)
            {
                sockets.AllowAutoRedirect = false;
            }
            else if (handler is HttpClientHandler http)
            {
                http.AllowAutoRedirect = false;
            }
        });
        services.AddHttpClient<AquaCoAdapter>((provider, client) =>
        {
            var configuration = provider.GetRequiredService<AquaCoConfiguration>();
            client.BaseAddress = configuration.BaseAddress;
            client.Timeout = configuration.Timeout;
        }).ConfigurePrimaryHttpMessageHandler((handler, _) =>
        {
            if (handler is SocketsHttpHandler sockets)
            {
                sockets.AllowAutoRedirect = false;
            }
            else if (handler is HttpClientHandler http)
            {
                http.AllowAutoRedirect = false;
            }
        });
        return services.AddScoped<IBillerIntegrationApi, BillerIntegrationApi>();
    }
}
