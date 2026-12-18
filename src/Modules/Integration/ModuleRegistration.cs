using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Routing;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Integration.Application;
using PayLink.Integration.Contracts;
using PayLink.Integration.Contracts.Interfaces;
using PayLink.Integration.Contracts.Jobs;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration;

public static class ModuleRegistration
{
    public static IServiceCollection AddIntegrationModule(this IServiceCollection services)
    {
        services.AddPayLinkMigration("integration", 1, IntegrationMigration.Sql);
        services.AddPayLinkMigration("integration", 2, IntegrationCallbackMigration.Sql);
        services.AddPayLinkMigration("integration", 3, IntegrationRecoveryMigration.Sql);
        services.AddPayLinkMigration("integration", 4, IntegrationSettlementMigration.Sql);
        services.AddScoped<ExecutionRepository>();
        services.AddScoped<RecoveryRepository>();
        services.AddScoped<CallbackRepository>();
        services.AddScoped<SettlementRepository>();
        services.AddScoped<ICallbackAcceptance, TopUpNetCallbackHandler>();
        services.AddScoped<IBillerExecutionApi, BillerExecutionApi>();
        services.AddPayLinkJobHandler<StatusCheckDueV1, StatusCheckJobHandler>(nameof(StatusCheckDueV1), 1);
        services.AddPayLinkJobHandler<ConfirmationDeadlineDueV1, ConfirmationDeadlineJobHandler>(
            nameof(ConfirmationDeadlineDueV1), 1);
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
        services.AddSingleton(provider =>
        {
            var topup = TopUpNetConfiguration.Read(provider.GetService<IConfiguration>());
            var electro = provider.GetRequiredService<ElectroCoV1Configuration>();
            var aqua = provider.GetRequiredService<AquaCoConfiguration>();
            if (topup.Service is { } service &&
                (electro.Service?.BillerId == service.BillerId || aqua.Service?.BillerId == service.BillerId))
            {
                throw new InvalidOperationException("A biller ID cannot select multiple provider adapters.");
            }

            return topup;
        });
        services.AddSingleton(provider => TestCoConfiguration.Read(provider.GetService<IConfiguration>()));
        services.AddSingleton(provider => new BillerIsolationRegistry(
            provider.GetService<IConfiguration>(), provider.GetService<IClock>() ?? new BillerWallClock(),
            provider.GetRequiredService<ElectroCoV1Configuration>(),
            provider.GetRequiredService<AquaCoConfiguration>(),
            provider.GetRequiredService<TopUpNetConfiguration>(),
            provider.GetRequiredService<TestCoConfiguration>()));
        services.AddHttpClient<ElectroCoV1Adapter>((provider, client) =>
        {
            var configuration = provider.GetRequiredService<ElectroCoV1Configuration>();
            client.BaseAddress = configuration.BaseAddress;
            client.Timeout = provider.GetRequiredService<BillerIsolationRegistry>().Electro.Settings.OverallTimeout;
        }).AddHttpMessageHandler(provider => new BillerIsolationHandler(
            provider.GetRequiredService<BillerIsolationRegistry>().Electro))
        .ConfigurePrimaryHttpMessageHandler((handler, _) =>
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
        services.AddHttpClient<ElectroCoV2Adapter>((provider, client) =>
        {
            var configuration = provider.GetRequiredService<ElectroCoV1Configuration>();
            client.BaseAddress = configuration.BaseAddress;
            client.Timeout = provider.GetRequiredService<BillerIsolationRegistry>().Electro.Settings.OverallTimeout;
        }).AddHttpMessageHandler(provider => new BillerIsolationHandler(
            provider.GetRequiredService<BillerIsolationRegistry>().Electro))
        .ConfigurePrimaryHttpMessageHandler((handler, _) =>
        {
            if (handler is SocketsHttpHandler sockets)
                sockets.AllowAutoRedirect = false;
            else if (handler is HttpClientHandler http)
                http.AllowAutoRedirect = false;
        });
        services.AddHttpClient<AquaCoAdapter>((provider, client) =>
        {
            var configuration = provider.GetRequiredService<AquaCoConfiguration>();
            client.BaseAddress = configuration.BaseAddress;
            client.Timeout = provider.GetRequiredService<BillerIsolationRegistry>().Aqua.Settings.OverallTimeout;
        }).AddHttpMessageHandler(provider => new BillerIsolationHandler(
            provider.GetRequiredService<BillerIsolationRegistry>().Aqua))
        .ConfigurePrimaryHttpMessageHandler((handler, _) =>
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
        services.AddHttpClient<TopUpNetAdapter>((provider, client) =>
        {
            var configuration = provider.GetRequiredService<TopUpNetConfiguration>();
            client.BaseAddress = configuration.BaseAddress;
            client.Timeout = provider.GetRequiredService<BillerIsolationRegistry>().TopUp.Settings.OverallTimeout;
        }).AddHttpMessageHandler(provider => new BillerIsolationHandler(
            provider.GetRequiredService<BillerIsolationRegistry>().TopUp))
        .ConfigurePrimaryHttpMessageHandler((handler, _) =>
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
        services.AddHttpClient<TestCoAdapter>((provider, client) =>
        {
            var configuration = provider.GetRequiredService<TestCoConfiguration>();
            client.BaseAddress = configuration.BaseAddress;
            client.Timeout = provider.GetRequiredService<BillerIsolationRegistry>().TestCo.Settings.OverallTimeout;
        }).AddHttpMessageHandler(provider => new BillerIsolationHandler(
            provider.GetRequiredService<BillerIsolationRegistry>().TestCo))
        .ConfigurePrimaryHttpMessageHandler((handler, _) =>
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
        services.AddHttpClient<SettlementDownloader>()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddScoped<BillerAdapterRegistry>();
        return services.AddScoped<IBillerIntegrationApi, BillerIntegrationApi>();
    }

    public static IEndpointRouteBuilder MapIntegrationModule(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapTopUpNetCallback();
}
