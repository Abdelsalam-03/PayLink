using Microsoft.Extensions.DependencyInjection;

namespace PayLink.Audit;

public static class ModuleRegistration
{
    public static IServiceCollection AddAuditModule(this IServiceCollection services) => services;
}
