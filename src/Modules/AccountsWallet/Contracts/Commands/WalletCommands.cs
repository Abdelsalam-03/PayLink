using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.AccountsWallet.Contracts.Commands;

public sealed record TopUpCustomerCommand(
    OperationKey OperationKey, Guid AgentId, Guid CustomerId, Money Amount, ActorContext Actor);

public sealed record FundAgentSimulationCommand(
    OperationKey OperationKey, Guid AgentId, Money Amount, ActorContext Actor);

public sealed record HoldRequest(
    string PaymentReference, Guid WalletId, Money Total, ActorContext Actor, OperationKey OperationKey);

public sealed record CaptureRequest(
    Guid HoldId,
    string PaymentReference,
    Guid BillerId,
    Money Principal,
    Money Fee,
    CommissionAllocation? Commission,
    ActorContext Actor,
    OperationKey OperationKey);

public sealed record ReleaseFundsRequest(
    Guid HoldId, string PaymentReference, Guid FailureEvidenceId, OperationKey OperationKey, ActorContext Actor);
