using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PayLink.Api.Composition;
using PayLink.Fees;
using PayLink.Fees.Contracts.Interfaces;
using PayLink.Notifications;
using PayLink.Notifications.Contracts.Interfaces;
using PayLink.Reconciliation;
using PayLink.Reconciliation.Contracts.Interfaces;

namespace PayLink.Tests;

public sealed class HostCompositionTests
{
    [Fact]
    public async Task AddPayLink_BuildsWithScopeAndBuildValidation_AndExposesPart4ServicesAndRoutes()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });

        builder.Services.AddPayLink(builder.Configuration);

        await using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        await using var scope = provider.CreateAsyncScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IFeesApi>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ICommissionsApi>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<INotificationsApi>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IReconciliationApi>());

        await using var app = builder.Build();
        app.MapFeesEndpoints();
        app.MapNotificationsEndpoints();
        app.MapReconciliationEndpoints();

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(ds => ds.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText)
            .ToArray();

        Assert.Contains("/api/v1/admin/fees", routes);
        Assert.Contains("/api/v1/admin/fees/{ruleId:guid}", routes);
        Assert.Contains("/api/v1/admin/promotions/{billerId:guid}", routes);
        Assert.Contains("/api/v1/support/payments/{reference}/notifications", routes);
        Assert.Contains("/api/v1/support/reconciliation/reports", routes);
        Assert.Contains("/api/v1/support/reconciliation/reports/{id:guid}", routes);
        Assert.Contains("/api/v1/support/reconciliation/discrepancies/{id:guid}/review", routes);
    }
}
