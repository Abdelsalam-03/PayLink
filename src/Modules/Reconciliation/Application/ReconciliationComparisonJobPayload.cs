namespace PayLink.Reconciliation.Application;

internal sealed record ReconciliationComparisonJobPayload(Guid ImportId, DateTimeOffset CutoffUtc, string CorrelationId);
