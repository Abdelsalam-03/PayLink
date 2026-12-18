<<<<<<< HEAD
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Integration.Contracts.Events;
using PayLink.Payments.Application;
using PayLink.Payments.Contracts.Interfaces;
using PayLink.Payments.Infrastructure;
using PayLink.Payments.Presentation;
=======
using Microsoft.Extensions.DependencyInjection;
>>>>>>> bd776b9b88f1707ab0c0f7a60e44c90021c4057c

namespace PayLink.Payments;

public static class ModuleRegistration
{
<<<<<<< HEAD
    public static IServiceCollection AddPaymentsModule(this IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddScoped<PaymentRepository>();
        services.TryAddScoped<PaymentDependencies>();
        services.TryAddScoped<PaymentLog>();
        services.TryAddScoped<PaymentConfirmation>();
        services.TryAddScoped<PaymentOutcomes>();
        services.TryAddScoped<IPaymentOutcomeHandler>(provider => provider.GetRequiredService<PaymentOutcomes>());
        services.TryAddScoped<IPaymentsApi, PaymentsService>();

        services.AddPayLinkEventHandler<BillerOutcomeObservedV1, BillerOutcomeHandler>(
            nameof(BillerOutcomeObservedV1), 1, "payments.biller-outcome.v1");
        services.AddPayLinkJobHandler<DispatchPaymentV1, PaymentDispatcher>(PaymentConfirmation.DispatchJobType, 1);

        using var stream = typeof(ModuleRegistration).Assembly.GetManifestResourceStream(
            "PayLink.Payments.Infrastructure.Migrations.001_payments.sql")
            ?? throw new InvalidOperationException("The PayLink.Payments migration resource is missing.");
        using var reader = new StreamReader(stream);
        services.AddPayLinkMigration("payments", 1, reader.ReadToEnd());
        return services;
    }

    public static IEndpointRouteBuilder MapPaymentsEndpoints(this IEndpointRouteBuilder endpoints) =>
        PaymentsEndpoints.Map(endpoints);
=======
    public static IServiceCollection AddPaymentsModule(this IServiceCollection services) => services;
>>>>>>> bd776b9b88f1707ab0c0f7a60e44c90021c4057c
}
