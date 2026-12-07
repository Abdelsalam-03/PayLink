using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.Audit.Contracts.Interfaces;

public interface IAuditApi
{
    Task<Result<AuditId>> AppendFinancialAsync(
        FinancialAuditRecord record, ITransactionContext transaction, CancellationToken cancellationToken = default);

    Task<Result<AuditId>> AppendAdministrativeAsync(
        AdministrativeAuditRecord record, ITransactionContext transaction, CancellationToken cancellationToken = default);

    // Pass a transaction for lifecycle records that accompany a state change. Rejected work can be logged separately.
    Task<Result<AuditId>> AppendSecurityOrLifecycleAsync(
        SecurityOrLifecycleAuditRecord record,
        ITransactionContext? transaction = null,
        CancellationToken cancellationToken = default);

    Task<Result<Page<AuditView>>> GetAuditHistoryAsync(
        AuditHistoryQuery query, CancellationToken cancellationToken = default);
}
