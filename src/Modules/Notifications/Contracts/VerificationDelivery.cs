using PayLink.AccountsWallet.Contracts.Events;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Notifications.Contracts.DTOs;

namespace PayLink.Notifications.Contracts;

// The verification event handler records local intent in its inbox transaction.
internal interface IVerificationDelivery
{
    Task<Result<DeliveryIntent>> EnqueueVerificationAsync(
        VerificationRequestedV1 request, ITransactionContext transaction, CancellationToken cancellationToken = default);
}
