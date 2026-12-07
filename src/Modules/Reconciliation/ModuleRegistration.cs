using Microsoft.Extensions.DependencyInjection;

namespace PayLink.Reconciliation;

public static class ModuleRegistration
{
    public static IServiceCollection AddReconciliationModule(this IServiceCollection services) => services;
}
