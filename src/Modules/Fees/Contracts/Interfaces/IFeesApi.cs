using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Fees.Contracts.Commands;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Contracts.Queries;

namespace PayLink.Fees.Contracts.Interfaces;

public interface IFeesApi
{
    // Confirmation can calculate against the current pricing inside the caller's transaction.
    Task<Result<PricingQuote>> CalculateQuoteAsync(
        CalculateQuoteQuery query, ITransactionContext? transaction = null, CancellationToken cancellationToken = default);

    Task<Result<long>> GetPricingVersionAsync(
        GetPricingVersionQuery query, ITransactionContext? transaction = null, CancellationToken cancellationToken = default);

    Task<Result<FeeRuleSnapshot>> UpsertFeeRuleAsync(
        UpsertFeeRuleCommand command, CancellationToken cancellationToken = default);

    Task<Result<PromotionSnapshot>> SetPromotionAsync(
        SetPromotionCommand command, CancellationToken cancellationToken = default);

    Task<Result<Page<FeeRuleSnapshot>>> GetFeeRulesAsync(
        GetFeeRulesQuery query, CancellationToken cancellationToken = default);
}
