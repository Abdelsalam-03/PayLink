using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Reconciliation.Contracts.Commands;
using PayLink.Reconciliation.Contracts.DTOs;
using PayLink.Reconciliation.Contracts.Queries;

namespace PayLink.Reconciliation.Contracts.Interfaces;

public interface IReconciliationApi
{
    Task<Result<Page<ReconciliationRun>>> ListReportsAsync(
        ListReportsQuery query, CancellationToken cancellationToken = default);

    Task<Result<Page<DiscrepancyView>>> ListDiscrepanciesAsync(
        ListDiscrepanciesQuery query, CancellationToken cancellationToken = default);

    Task<Result<ReconciliationReport>> GetReportAsync(
        GetReportQuery query, CancellationToken cancellationToken = default);

    Task<Result<ReviewResult>> MarkReviewedAsync(
        MarkReviewedCommand command, CancellationToken cancellationToken = default);
}
