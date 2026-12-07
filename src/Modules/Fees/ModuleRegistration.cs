using Microsoft.Extensions.DependencyInjection;

namespace PayLink.Fees;

public static class ModuleRegistration
{
    public static IServiceCollection AddFeesModule(this IServiceCollection services) => services;
}
