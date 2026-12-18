using Microsoft.Extensions.Diagnostics.HealthChecks;
using PayLink.BuildingBlocks.Infrastructure;

namespace PayLink.Api.Configuration;

internal static class DatabaseConfiguration
{
    public static void AddFoundationDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        var databaseOptions = configuration.GetSection("PayLink:Database");
        var healthChecks = services.AddHealthChecks();

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            healthChecks.AddCheck("postgresql", () => HealthCheckResult.Unhealthy("PostgreSQL connection required."),
                tags: ["ready"]);
        }

        services.AddPayLinkInfrastructure(connectionString, options => databaseOptions.Bind(options));
    }
}
