using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Fees.Contracts.DTOs;

namespace PayLink.Fees.Contracts.Commands;

public sealed record UpsertFeeRuleCommand(
    ActorContext Actor, Guid RuleId, ServiceKey Service, FeeRuleDefinition Rule, bool IsActive, long? ExpectedVersion);

public sealed record SetPromotionCommand(
    ActorContext Actor,
    Guid BillerId,
    DateOnly StartsOn,
    DateOnly EndsOnInclusive,
    long? ExpectedVersion);

public sealed record RecordCommissionCommand(
    string PaymentReference,
    Guid AgentAccountId,
    Money FeeBase,
    decimal AgreedRate,
    Money Amount,
    OperationKey OperationKey);
