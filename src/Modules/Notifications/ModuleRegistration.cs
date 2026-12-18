using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.AccountsWallet.Contracts.Events;
using PayLink.BuildingBlocks.Infrastructure;
using PayLink.Notifications.Application;
using PayLink.Notifications.Contracts;
using PayLink.Notifications.Contracts.Interfaces;
using PayLink.Notifications.Domain;
using PayLink.Notifications.Infrastructure;
using PayLink.Notifications.Presentation;
using PayLink.Payments.Contracts.Events;

namespace PayLink.Notifications;

public static class ModuleRegistration
{
    public static IServiceCollection AddNotificationsModule(this IServiceCollection services) =>
        services.AddNotificationsModule(configuration: null);

    public static IServiceCollection AddNotificationsModule(
        this IServiceCollection services,
        IConfiguration? configuration)
    {
        var options = new NotificationOptions();
        configuration?.GetSection(NotificationOptions.SectionName).Bind(options);

        services.TryAddSingleton(options);
        services.TryAddScoped<INotificationRepository, PostgresNotificationRepository>();
        services.TryAddScoped<INotificationChannelSender, LoggingNotificationChannelSender>();
        services.TryAddScoped<NotificationsService>();
        services.TryAddScoped<INotificationsApi>(sp => sp.GetRequiredService<NotificationsService>());
        services.TryAddScoped<IVerificationDelivery>(sp => sp.GetRequiredService<NotificationsService>());

        var assembly = typeof(ModuleRegistration).Assembly;
        using var stream = assembly.GetManifestResourceStream(
            "PayLink.Notifications.Infrastructure.Migrations.001_notifications.sql")
            ?? throw new InvalidOperationException("The PayLink.Notifications migration resource is missing.");
        using var reader = new StreamReader(stream);
        services.AddPayLinkMigration("notifications", 1, reader.ReadToEnd());

        services.AddPayLinkEventHandler<VerificationRequestedV1, VerificationRequestedHandler>(
            nameof(VerificationRequestedV1), 1, "notifications.verification-requested.v1");
        services.AddPayLinkEventHandler<PaymentOutcomeV1, PaymentOutcomeNotificationHandler>(
            nameof(PaymentOutcomeV1), 1, "notifications.payment-outcome.v1");
        services.AddPayLinkJobHandler<NotificationDeliveryJobPayload, NotificationDeliveryJobHandler>(
            NotificationsService.DeliverJobType, 1);

        return services;
    }

    public static IEndpointRouteBuilder MapNotificationsEndpoints(this IEndpointRouteBuilder endpoints) =>
        NotificationsEndpoints.Map(endpoints);
}
