using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Domain;

namespace PayLink.Fees.Application;

internal interface IFeesRepository
{
    Task<StoredFeeRule?> GetActiveRuleByServiceAsync(ServiceKey service, ITransactionContext transaction, CancellationToken cancellationToken);
    Task<StoredFeeRule?> GetRuleByIdAsync(Guid ruleId, ITransactionContext transaction, CancellationToken cancellationToken, bool forUpdate = false);
    Task<StoredPromotion?> GetPromotionByBillerAsync(Guid billerId, ITransactionContext transaction, CancellationToken cancellationToken, bool forUpdate = false);
    Task<IReadOnlyList<StoredFeeRule>> ListRulesAsync(
        Guid? billerId, ServiceKey? service, bool activeOnly, Guid? afterRuleId, int limit, ITransactionContext transaction, CancellationToken cancellationToken);
    Task<StoredFeeRule?> TryUpsertRuleAsync(
        Guid ruleId, ServiceKey service, FeeRuleDefinition definition, bool isActive, long? expectedPreviousVersion, long nextVersion, ITransactionContext transaction, CancellationToken cancellationToken);
    Task<StoredPromotion?> TryUpsertPromotionAsync(
        Guid promotionId, Guid billerId, DateOnly startsOn, DateOnly endsOnInclusive, long? expectedPreviousVersion, long nextVersion, ITransactionContext transaction, CancellationToken cancellationToken);
    Task<CommissionRecord?> GetCommissionByPaymentReferenceAsync(string paymentReference, ITransactionContext transaction, CancellationToken cancellationToken);
    Task<CommissionRecord?> GetCommissionByOperationKeyAsync(string operationKey, ITransactionContext transaction, CancellationToken cancellationToken);
    Task<CommissionRecord> InsertCommissionAsync(CommissionRecord record, ITransactionContext transaction, CancellationToken cancellationToken);
}
