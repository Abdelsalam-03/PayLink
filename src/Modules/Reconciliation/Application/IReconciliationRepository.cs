using PayLink.BuildingBlocks.Contracts.Transactions;
using PayLink.Reconciliation.Contracts.DTOs;
using PayLink.Reconciliation.Domain;

namespace PayLink.Reconciliation.Application;

internal interface IReconciliationRepository
{
    Task UpsertPaymentProjectionAsync(
        PaymentProjectionRecord projection, ITransactionContext transaction, CancellationToken cancellationToken);

    Task UpsertSettlementImportAsync(
        SettlementImportRecord import, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<IReadOnlyList<SettlementImportRecord>> ListUncomparedImportsForDayAsync(
        DateOnly cairoDay, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<ReconciliationRun?> GetRunByImportAndCutoffAsync(
        Guid importId, DateTimeOffset cutoffUtc, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<ReconciliationRun?> GetRunByIdAsync(
        Guid runId, ITransactionContext transaction, CancellationToken cancellationToken);

    Task<ReconciliationRun> InsertRunAndDiscrepanciesAsync(
        ReconciliationRun run,
        IReadOnlyList<DiscrepancyRecord> discrepancies,
        ITransactionContext transaction,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ReconciliationRun>> ListRunsAsync(
        DateOnly? cairoDay,
        Guid? billerId,
        bool? isEvidenceComplete,
        (DateTimeOffset CompletedAtUtc, Guid RunId)? cursor,
        int limit,
        ITransactionContext transaction,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<DiscrepancyRecord>> ListDiscrepanciesAsync(
        DateOnly? cairoDay,
        Guid? billerId,
        Guid? runId,
        DiscrepancyReviewState? reviewState,
        string? paymentReference,
        Guid? afterDiscrepancyId,
        int limit,
        ITransactionContext transaction,
        CancellationToken cancellationToken);

    Task<DiscrepancyRecord?> GetDiscrepancyByIdAsync(
        Guid discrepancyId, ITransactionContext transaction, CancellationToken cancellationToken, bool forUpdate = false);

    Task<bool> TryMarkDiscrepancyReviewedAsync(
        DiscrepancyRecord updated, ITransactionContext transaction, CancellationToken cancellationToken);
}
