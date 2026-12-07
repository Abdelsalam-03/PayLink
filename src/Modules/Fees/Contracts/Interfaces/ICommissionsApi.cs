using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Fees.Contracts.Commands;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fees.Contracts.Queries;

namespace PayLink.Fees.Contracts.Interfaces;

public interface ICommissionsApi
{
    Task<Result<CommissionRecord>> RecordCommissionAsync(
        RecordCommissionCommand command, ITransactionContext transaction, CancellationToken cancellationToken = default);

    Task<Result<CommissionRecord>> GetCommissionAsync(
        GetCommissionQuery query, CancellationToken cancellationToken = default);
}
