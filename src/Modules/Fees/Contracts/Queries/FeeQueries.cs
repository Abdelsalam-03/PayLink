using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Fees.Contracts.Queries;

public sealed record CalculateQuoteQuery(
    ServiceKey Service, Money Principal, DateTimeOffset EvaluatedAtUtc, bool AgentAssisted);

public sealed record GetPricingVersionQuery(ServiceKey Service);

// Order by RuleId ascending across pages.
public sealed record GetFeeRulesQuery(
    ActorContext Actor, PageRequest Page, Guid? BillerId = null, ServiceKey? Service = null, bool ActiveOnly = false);

public sealed record GetCommissionQuery(string PaymentReference);
