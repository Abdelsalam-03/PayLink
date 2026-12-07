using Microsoft.Extensions.DependencyInjection;

namespace PayLink.Payments;

public static class ModuleRegistration
{
    public static IServiceCollection AddPaymentsModule(this IServiceCollection services) => services;
}
