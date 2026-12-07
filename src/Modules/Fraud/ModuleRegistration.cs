using Microsoft.Extensions.DependencyInjection;

namespace PayLink.Fraud;

public static class ModuleRegistration
{
    public static IServiceCollection AddFraudModule(this IServiceCollection services) => services;
}
