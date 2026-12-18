using PayLink.AccountsWallet.Contracts.Interfaces;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.Catalog.Contracts.Interfaces;
using PayLink.Fees.Contracts.Interfaces;
using PayLink.Fraud.Contracts.Interfaces;
using PayLink.Integration.Contracts.Interfaces;

namespace PayLink.Payments.Application;

/// <summary>
/// Other parts' APIs. They are optional so the host still builds before every part is merged;
/// workflows fail with TransientInfrastructureError until the one they need is registered.
/// </summary>
internal sealed class PaymentDependencies(
    IAccountsApi? accounts = null,
    IWalletApi? wallet = null,
    IAuditApi? audit = null,
    IBillerCatalogApi? catalog = null,
    IBillerIntegrationApi? integration = null,
    IBillerExecutionApi? execution = null,
    IFeesApi? fees = null,
    ICommissionsApi? commissions = null,
    IFraudApi? fraud = null)
{
    public bool IsComplete => accounts is not null && wallet is not null && audit is not null && catalog is not null
        && integration is not null && execution is not null && fees is not null && commissions is not null
        && fraud is not null;

    public IAccountsApi Accounts => Require(accounts);
    public IWalletApi Wallet => Require(wallet);
    public IAuditApi Audit => Require(audit);
    public IBillerCatalogApi Catalog => Require(catalog);
    public IBillerIntegrationApi Integration => Require(integration);
    public IBillerExecutionApi Execution => Require(execution);
    public IFeesApi Fees => Require(fees);
    public ICommissionsApi Commissions => Require(commissions);
    public IFraudApi Fraud => Require(fraud);

    private static T Require<T>(T? service) where T : class =>
        service ?? throw new PaymentStepException(
            BuildingBlocks.Contracts.Common.ErrorCode.TransientInfrastructureError);
}

/// <summary>Thrown inside a transaction so that every write in it rolls back.</summary>
internal sealed class PaymentStepException(BuildingBlocks.Contracts.Common.ErrorCode code)
    : Exception($"A payment step failed with {code}.")
{
    public BuildingBlocks.Contracts.Common.ErrorCode Code { get; } = code;

    public static T Require<T>(BuildingBlocks.Contracts.Common.Result<T> result) =>
        result.IsSuccess ? result.Value! : throw new PaymentStepException(result.Error!.Value);
}
