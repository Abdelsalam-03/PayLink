using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace PayLink.Api.Endpoints;

internal static class HealthEndpoints
{
    public static void MapPayLinkHealth(this WebApplication app)
    {
        app.MapGet("/health", () => Results.Ok(new { status = HealthStatus.Get() }))
            .AllowAnonymous()
            .WithName("GetHealth");

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false })
            .AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("ready")
        }).AllowAnonymous();
    }
}
