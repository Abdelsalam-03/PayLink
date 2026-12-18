<<<<<<< HEAD
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Fraud.Application;
using PayLink.Fraud.Contracts.Interfaces;
using PayLink.Fraud.Infrastructure;
using PayLink.Fraud.Presentation;
=======
using Microsoft.Extensions.DependencyInjection;
>>>>>>> bd776b9b88f1707ab0c0f7a60e44c90021c4057c

namespace PayLink.Fraud;

public static class ModuleRegistration
{
<<<<<<< HEAD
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
=======
    public static IServiceCollection AddFraudModule(this IServiceCollection services) => services;
>>>>>>> bd776b9b88f1707ab0c0f7a60e44c90021c4057c
}
