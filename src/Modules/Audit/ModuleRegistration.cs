using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Routing;
using PayLink.Audit.Application;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.Audit.Infrastructure;
using PayLink.Audit.Presentation;
using PayLink.BuildingBlocks.Infrastructure;

namespace PayLink.Audit;

public static class ModuleRegistration
{
    public static IServiceCollection AddAuditModule(this IServiceCollection services)
    {
        var assembly = typeof(ModuleRegistration).Assembly;
        using var migrationStream = assembly.GetManifestResourceStream("PayLink.Audit.Migrations.001_audit.sql")
            ?? throw new InvalidOperationException("The Audit migration resource is missing.");
        using var migrationReader = new StreamReader(migrationStream);

        services.AddScoped<IAuditRepository, PostgresAuditRepository>();
        services.AddScoped<AuditService>();
        services.AddScoped<IAuditApi>(provider => provider.GetRequiredService<AuditService>());
        services.AddPayLinkMigration("audit", 1, migrationReader.ReadToEnd());
        return services;
    }

    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder endpoints) =>
        AuditEndpoints.MapAuditHistory(endpoints);
}
