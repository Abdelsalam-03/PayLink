using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Fraud.Application;
using PayLink.Fraud.Contracts.Interfaces;
using PayLink.Fraud.Infrastructure;
using PayLink.Fraud.Presentation;

namespace PayLink.Fraud;

public static class ModuleRegistration
{
    public static IServiceCollection AddFraudModule(this IServiceCollection services)
    {
        services.TryAddScoped<FraudRepository>();
        services.TryAddScoped<IFraudApi, FraudService>();

        using var stream = typeof(ModuleRegistration).Assembly.GetManifestResourceStream(
            "PayLink.Fraud.Infrastructure.Migrations.001_fraud.sql")
            ?? throw new InvalidOperationException("The PayLink.Fraud migration resource is missing.");
        using var reader = new StreamReader(stream);
        services.AddPayLinkMigration("fraud", 1, reader.ReadToEnd());
        return services;
    }

    public static IEndpointRouteBuilder MapFraudEndpoints(this IEndpointRouteBuilder endpoints) =>
        FraudEndpoints.Map(endpoints);
}
