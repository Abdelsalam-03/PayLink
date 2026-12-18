using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Domain;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.Audit.Application;

internal interface IAuditRepository
{
    Task InsertAsync(AuditEntry entry, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<Page<AuditView>> QueryHistoryAsync(
        AuditTarget? target,
        string? paymentReference,
        PageRequest page,
        ITransactionContext transaction,
        CancellationToken cancellationToken);
}