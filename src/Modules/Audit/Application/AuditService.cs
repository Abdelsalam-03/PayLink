using PayLink.Audit.Contracts.Commands;
using PayLink.Audit.Contracts.DTOs;
using PayLink.Audit.Contracts.Interfaces;
using PayLink.Audit.Contracts.Queries;
using PayLink.Audit.Domain;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.BuildingBlocks.Contracts.Transactions;

namespace PayLink.Audit.Application;

internal sealed class AuditService(
    IAuditRepository repository,
    ITransactionCoordinator coordinator) : IAuditApi
{
    public async Task<Result<AuditId>> AppendFinancialAsync(
        FinancialAuditRecord record,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(transaction);

        var correlationId = string.IsNullOrWhiteSpace(record.CorrelationId)
            ? record.FinancialTransactionId.ToString("N")
            : record.CorrelationId;

        if (record.FinancialTransactionId == Guid.Empty
            || record.MovementId == Guid.Empty
            || string.IsNullOrWhiteSpace(record.Purpose))
        {
            return Result<AuditId>.Failure(ErrorCode.InvalidInput, correlationId);
        }

        var entry = AuditEntry.CreateFinancial(record);
        await repository.InsertAsync(entry, transaction, cancellationToken);
        return Result<AuditId>.Success(entry.AuditId, correlationId);
    }

    public async Task<Result<AuditId>> AppendAdministrativeAsync(
        AdministrativeAuditRecord record,
        ITransactionContext transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(transaction);

        var correlationId = string.IsNullOrWhiteSpace(record.CorrelationId) ? "audit" : record.CorrelationId;

        if (string.IsNullOrWhiteSpace(record.Action)
            || string.IsNullOrWhiteSpace(record.Reason)
            || string.IsNullOrWhiteSpace(record.Target.Type)
            || string.IsNullOrWhiteSpace(record.Target.Id)
            || string.IsNullOrWhiteSpace(record.CorrelationId))
        {
            return Result<AuditId>.Failure(ErrorCode.InvalidInput, correlationId);
        }

        var entry = AuditEntry.CreateAdministrative(record);
        await repository.InsertAsync(entry, transaction, cancellationToken);
        return Result<AuditId>.Success(entry.AuditId, record.CorrelationId);
    }

    public async Task<Result<AuditId>> AppendSecurityOrLifecycleAsync(
        SecurityOrLifecycleAuditRecord record,
        ITransactionContext? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        var correlationId = string.IsNullOrWhiteSpace(record.CorrelationId) ? "audit" : record.CorrelationId;

        if (string.IsNullOrWhiteSpace(record.Action)
            || string.IsNullOrWhiteSpace(record.Reason)
            || string.IsNullOrWhiteSpace(record.CorrelationId))
        {
            return Result<AuditId>.Failure(ErrorCode.InvalidInput, correlationId);
        }

        var entry = AuditEntry.CreateSecurityOrLifecycle(record);

        if (transaction is not null)
        {
            await repository.InsertAsync(entry, transaction, cancellationToken);
            return Result<AuditId>.Success(entry.AuditId, record.CorrelationId);
        }

        return await coordinator.ExecuteAsync(async (tx, ct) =>
        {
            await repository.InsertAsync(entry, tx, ct);
            return TransactionDecision<Result<AuditId>>.Commit(
                Result<AuditId>.Success(entry.AuditId, record.CorrelationId));
        }, cancellationToken);
    }

    public async Task<Result<Page<AuditView>>> GetAuditHistoryAsync(
        AuditHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var correlationId = string.IsNullOrWhiteSpace(query.Actor.CorrelationId) ? "audit" : query.Actor.CorrelationId;

        if (query.Actor.Role == ActorRole.Anonymous)
        {
            return Result<Page<AuditView>>.Failure(ErrorCode.Unauthenticated, correlationId);
        }

        if (query.Actor.Role is not (ActorRole.Administrator or ActorRole.Support or ActorRole.System))
        {
            return Result<Page<AuditView>>.Failure(ErrorCode.Forbidden, correlationId);
        }

        var hasTarget = query.Target is not null
            && !string.IsNullOrWhiteSpace(query.Target.Type)
            && !string.IsNullOrWhiteSpace(query.Target.Id);
        var hasPaymentRef = !string.IsNullOrWhiteSpace(query.PaymentReference);

        if ((!hasTarget && !hasPaymentRef)
            || query.Page.Limit is < 1 or > 100
            || !AuditHistoryCursorCodec.TryDecode(query.Page.Cursor, out _))
        {
            return Result<Page<AuditView>>.Failure(ErrorCode.InvalidInput, correlationId);
        }

        return await coordinator.ExecuteAsync(async (tx, ct) =>
        {
            var page = await repository.QueryHistoryAsync(
                query.Target, query.PaymentReference, query.Page, tx, ct);
            return TransactionDecision<Result<Page<AuditView>>>.Rollback(
                Result<Page<AuditView>>.Success(page, correlationId));
        }, cancellationToken);
    }
}