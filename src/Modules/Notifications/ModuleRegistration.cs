using Microsoft.Extensions.DependencyInjection;

namespace PayLink.Notifications;

public static class ModuleRegistration
{
    public static IServiceCollection AddNotificationsModule(this IServiceCollection services) => services;
}
