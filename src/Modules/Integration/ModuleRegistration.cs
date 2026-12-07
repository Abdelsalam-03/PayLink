using Microsoft.Extensions.DependencyInjection;

namespace PayLink.Integration;

public static class ModuleRegistration
{
    public static IServiceCollection AddIntegrationModule(this IServiceCollection services) => services;
}
