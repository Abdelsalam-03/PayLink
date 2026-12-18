using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Reconciliation.Contracts.DTOs;

namespace PayLink.Reconciliation.Contracts;

// The module invokes comparison from durable local work after any external file retrieval.
internal interface IReconciliationComparison
{
    Task<Result<ReconciliationRun>> RunComparisonAsync(
        RunComparisonCommand command, CancellationToken cancellationToken = default);
}

internal sealed record RunComparisonCommand(Guid ImportId, DateTimeOffset CutoffUtc, string CorrelationId);
