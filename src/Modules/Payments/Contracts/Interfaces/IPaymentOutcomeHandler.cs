using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Payments.Contracts.DTOs;

namespace PayLink.Payments.Contracts.Interfaces;

// The module-facing outcome boundary participates in the caller's T3, T4, or T5 transaction.
public interface IPaymentOutcomeHandler
{
    Task<Result<PaymentResult>> ApplyBillerOutcomeAsync(
        OutcomeEvidence evidence, ITransactionContext transaction, CancellationToken cancellationToken = default);
}
