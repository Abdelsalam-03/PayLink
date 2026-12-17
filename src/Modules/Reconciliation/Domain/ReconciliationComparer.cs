using System.Collections.Immutable;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Reconciliation.Contracts.DTOs;

namespace PayLink.Reconciliation.Domain;

internal static class ReconciliationComparer
{
    internal static ImmutableArray<DiscrepancyRecord> Compare(
        Guid runId,
        SettlementImportResult import,
        IReadOnlyList<SettlementRow> settlementRows,
        IReadOnlyList<SettlementPaymentView> payLinkPayments)
    {
        var isEvidenceComplete = import.IsComplete && import.IsVerified;
        var paymentsByRef = payLinkPayments.ToDictionary(p => p.PaymentReference, StringComparer.Ordinal);
        var rowsByRef = settlementRows
            .GroupBy(r => r.PaymentReference, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var allRefs = paymentsByRef.Keys
            .Union(rowsByRef.Keys, StringComparer.Ordinal)
            .OrderBy(r => r, StringComparer.Ordinal);

        var discrepancies = ImmutableArray.CreateBuilder<DiscrepancyRecord>();
        foreach (var reference in allRefs)
        {
            paymentsByRef.TryGetValue(reference, out var payment);
            rowsByRef.TryGetValue(reference, out var rows);

            if (payment is null && rows is not null)
            {
                var row = rows[0];
                discrepancies.Add(CreateDiscrepancy(
                    runId, import, reference,
                    payLinkStatus: null, payLinkPrincipal: null,
                    billerStatus: row.Outcome, billerPrincipal: row.Principal,
                    DiscrepancyType.MissingFromPayLink, isEvidenceComplete));
                continue;
            }

            if (payment is not null && rows is null)
            {
                if (payment.Status is PaymentStatus.Completed or PaymentStatus.Unknown or PaymentStatus.SentToBiller)
                {
                    discrepancies.Add(CreateDiscrepancy(
                        runId, import, reference,
                        payment.Status, payment.Principal,
                        billerStatus: null, billerPrincipal: null,
                        DiscrepancyType.MissingFromSettlement, isEvidenceComplete));
                }
                continue;
            }

            if (payment is not null && rows is not null)
            {
                var row = rows[0];
                if (rows.Length > 1 || !OutcomesMatch(payment.Status, row.Outcome))
                {
                    discrepancies.Add(CreateDiscrepancy(
                        runId, import, reference,
                        payment.Status, payment.Principal,
                        row.Outcome, row.Principal,
                        DiscrepancyType.OutcomeMismatch, isEvidenceComplete));
                    continue;
                }

                if (payment.Status == PaymentStatus.Completed
                    && row.Outcome == BillerOutcome.Confirmed
                    && payment.Principal.Amount != row.Principal.Amount)
                {
                    discrepancies.Add(CreateDiscrepancy(
                        runId, import, reference,
                        payment.Status, payment.Principal,
                        row.Outcome, row.Principal,
                        DiscrepancyType.AmountMismatch, isEvidenceComplete));
                }
            }
        }

        return discrepancies.ToImmutable();
    }

    private static bool OutcomesMatch(PaymentStatus payLinkStatus, BillerOutcome billerOutcome) =>
        (payLinkStatus, billerOutcome) switch
        {
            (PaymentStatus.Completed, BillerOutcome.Confirmed) => true,
            (PaymentStatus.Failed or PaymentStatus.Refunded or PaymentStatus.Rejected, BillerOutcome.Refused) => true,
            _ => false
        };

    private static DiscrepancyRecord CreateDiscrepancy(
        Guid runId,
        SettlementImportResult import,
        string paymentReference,
        PaymentStatus? payLinkStatus,
        Money? payLinkPrincipal,
        BillerOutcome? billerStatus,
        Money? billerPrincipal,
        DiscrepancyType type,
        bool isEvidenceComplete) =>
        new(Guid.NewGuid(),
            runId,
            import.BillerId,
            import.CairoDay,
            paymentReference,
            payLinkStatus,
            payLinkPrincipal,
            billerStatus,
            billerPrincipal,
            type,
            EvidenceId: import.ImportId,
            IsEvidenceComplete: isEvidenceComplete,
            ReviewState: DiscrepancyReviewState.PendingReview,
            ReviewerAccountId: null,
            ReviewReason: null,
            ReviewedAtUtc: null);
}
