using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.BuildingBlocks.Contracts.Jobs;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Integration.Contracts.Events;
using PayLink.Payments.Contracts.Events;
using PayLink.Reconciliation.Application;
using PayLink.Reconciliation.Contracts;
using PayLink.Reconciliation.Contracts.Interfaces;
using PayLink.Reconciliation.Infrastructure;
using PayLink.Reconciliation.Presentation;

namespace PayLink.Reconciliation;

public static class ModuleRegistration
{
    public static IServiceCollection AddReconciliationModule(this IServiceCollection services)
    {
        services.TryAddScoped<IReconciliationRepository, PostgresReconciliationRepository>();
        services.TryAddScoped<ReconciliationService>();
        services.TryAddScoped<IReconciliationApi>(sp => sp.GetRequiredService<ReconciliationService>());
        services.TryAddScoped<IReconciliationComparison>(sp => sp.GetRequiredService<ReconciliationService>());

        var assembly = typeof(ModuleRegistration).Assembly;
        using var stream = assembly.GetManifestResourceStream(
            "PayLink.Reconciliation.Infrastructure.Migrations.001_reconciliation.sql")
            ?? throw new InvalidOperationException("The PayLink.Reconciliation migration resource is missing.");
        using var reader = new StreamReader(stream);
        services.AddPayLinkMigration("reconciliation", 1, reader.ReadToEnd());

        services.AddPayLinkEventHandler<PaymentHeldV1, PaymentHeldProjectionHandler>(
            nameof(PaymentHeldV1), 1, "reconciliation.payment-held.v1");
        services.AddPayLinkEventHandler<PaymentUnknownV1, PaymentUnknownProjectionHandler>(
            nameof(PaymentUnknownV1), 1, "reconciliation.payment-unknown.v1");
        services.AddPayLinkEventHandler<PaymentOutcomeV1, PaymentOutcomeProjectionHandler>(
            nameof(PaymentOutcomeV1), 1, "reconciliation.payment-outcome.v1");
        services.AddPayLinkEventHandler<SettlementReadyV1, SettlementReadyHandler>(
            nameof(SettlementReadyV1), 1, "reconciliation.settlement-ready.v1");
        services.AddPayLinkEventHandler<NightlyRunDueV1, NightlyRunDueHandler>(
            nameof(NightlyRunDueV1), 1, "reconciliation.nightly-run-due.v1");
        services.AddPayLinkJobHandler<ReconciliationComparisonJobPayload, ReconciliationComparisonJobHandler>(
            ReconciliationService.CompareJobType, 1);

        return services;
    }

    public static IEndpointRouteBuilder MapReconciliationEndpoints(this IEndpointRouteBuilder endpoints) =>
        ReconciliationEndpoints.Map(endpoints);
}
