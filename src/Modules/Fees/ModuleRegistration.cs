using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Fees.Application;
using PayLink.Fees.Contracts.Interfaces;
using PayLink.Fees.Domain;
using PayLink.Fees.Infrastructure;
using PayLink.Fees.Presentation;

namespace PayLink.Fees;

public static class ModuleRegistration
{
    public static IServiceCollection AddFeesModule(this IServiceCollection services) =>
        services.AddFeesModule(configuration: null);

    public static IServiceCollection AddFeesModule(this IServiceCollection services, IConfiguration? configuration)
    {
        var options = new FeesOptions();
        configuration?.GetSection(FeesOptions.SectionName).Bind(options);

        services.TryAddSingleton(options);
        services.TryAddScoped<IFeesRepository, PostgresFeesRepository>();
        services.TryAddScoped<IFeesApi, FeesService>();
        services.TryAddScoped<ICommissionsApi, CommissionsService>();

        var assembly = typeof(ModuleRegistration).Assembly;
        using var stream = assembly.GetManifestResourceStream("PayLink.Fees.Infrastructure.Migrations.001_fees.sql")
            ?? throw new InvalidOperationException("The PayLink.Fees migration resource is missing.");
        using var reader = new StreamReader(stream);
        services.AddPayLinkMigration("fees", 1, reader.ReadToEnd());

        return services;
    }

    public static IEndpointRouteBuilder MapFeesEndpoints(this IEndpointRouteBuilder endpoints) =>
        FeesEndpoints.Map(endpoints);
}
