using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Catalog.Application;
using PayLink.Catalog.Contracts.Interfaces;
using PayLink.Catalog.Infrastructure;
using PayLink.Catalog.Presentation;

namespace PayLink.Catalog;

public static class ModuleRegistration
{
    public static IServiceCollection AddCatalogModule(this IServiceCollection services) => services
        .AddPayLinkMigration("catalog", 1, CatalogMigration.Sql)
        .AddScoped<CatalogRepository>()
        .AddScoped<IBillerCatalogApi, CatalogApi>();

    public static IEndpointRouteBuilder MapCatalogModule(this IEndpointRouteBuilder endpoints)
    {
        CatalogEndpoints.Map(endpoints);
        return endpoints;
    }
}
