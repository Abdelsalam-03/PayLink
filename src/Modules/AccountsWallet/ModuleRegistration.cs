using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PayLink.AccountsWallet.Application;
using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.AccountsWallet.Infrastructure;
using PayLink.AccountsWallet.Presentation;
using PayLink.BuildingBlocks.Infrastructure;

namespace PayLink.AccountsWallet;

public static class ModuleRegistration
{
    public static IServiceCollection AddAccountsWalletModule(this IServiceCollection services)
    {
        var assembly = typeof(ModuleRegistration).Assembly;
        using var migrationStream = assembly.GetManifestResourceStream(
            "PayLink.AccountsWallet.Migrations.001_accounts_wallet.sql")
            ?? throw new InvalidOperationException("The AccountsWallet migration resource is missing.");
        using var migrationReader = new StreamReader(migrationStream);

        services.AddDataProtection();
        services.AddScoped<IAccountsWalletRepository, PostgresAccountsWalletRepository>();
        services.AddScoped<AccountsWalletService>();
        services.AddScoped<IAccountsApi>(provider => provider.GetRequiredService<AccountsWalletService>());
        services.AddScoped<IWalletApi>(provider => provider.GetRequiredService<AccountsWalletService>());
        services.AddPayLinkMigration("accounts_wallet", 1, migrationReader.ReadToEnd());
        return services;
    }

    public static IEndpointRouteBuilder MapAccountsWalletEndpoints(this IEndpointRouteBuilder endpoints) =>
        AccountsWalletEndpoints.Map(endpoints);
}
