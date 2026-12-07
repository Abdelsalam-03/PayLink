using Microsoft.Extensions.DependencyInjection;

namespace PayLink.AccountsWallet;

public static class ModuleRegistration
{
    public static IServiceCollection AddAccountsWalletModule(this IServiceCollection services) => services;
}
