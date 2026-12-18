using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Reconciliation.Contracts.DTOs;
using PayLink.Reconciliation.Domain;

namespace PayLink.Reconciliation.Tests;

public sealed class ReconciliationComparerTests
{
    private static readonly Guid BillerId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly ServiceKey Service = new(BillerId, Guid.Parse("20000000-0000-0000-0000-000000000002"));
    private static readonly DateOnly CairoDay = new(2026, 12, 15);
    private static readonly DateTimeOffset Cutoff = new(2026, 12, 15, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Compare_CleanMatchAndNonSettledAbsences_ProducesZeroDiscrepancies()
    {
        var import = CompleteImport();
        var rows = new[]
        {
            new SettlementRow("PAY-1", new Money(350m), BillerOutcome.Confirmed, Cutoff, "row-1")
        };
        var payments = new[]
        {
            new SettlementPaymentView("PAY-1", Service, new Money(350m), PaymentStatus.Completed, Cutoff.AddHours(-2), Cutoff.AddHours(-2), Cutoff.AddHours(-1), 3),
            new SettlementPaymentView("PAY-FAILED", Service, new Money(100m), PaymentStatus.Failed, Cutoff.AddHours(-2), Cutoff.AddHours(-2), Cutoff.AddHours(-1), 3),
            new SettlementPaymentView("PAY-REFUNDED", Service, new Money(100m), PaymentStatus.Refunded, Cutoff.AddHours(-2), Cutoff.AddHours(-2), Cutoff.AddHours(-1), 4),
            new SettlementPaymentView("PAY-REJECTED", Service, new Money(100m), PaymentStatus.Rejected, Cutoff.AddHours(-2), null, Cutoff.AddHours(-1), 2)
        };

        var discrepancies = ReconciliationComparer.Compare(Guid.NewGuid(), import, rows, payments);

        Assert.Empty(discrepancies);
    }

    [Fact]
    public void Compare_HC7_SettlementListsFailedOrRefundedPaymentAsConfirmed_FlagsOutcomeMismatch()
    {
        var import = CompleteImport();
        var rows = new[]
        {
            new SettlementRow("PAY-HC7-FAILED", new Money(350m), BillerOutcome.Confirmed, Cutoff, "row-1"),
            new SettlementRow("PAY-HC7-REFUNDED", new Money(200m), BillerOutcome.Confirmed, Cutoff, "row-2")
        };
        var payments = new[]
        {
            new SettlementPaymentView("PAY-HC7-FAILED", Service, new Money(350m), PaymentStatus.Failed, Cutoff.AddHours(-2), Cutoff.AddHours(-2), Cutoff.AddHours(-1), 3),
            new SettlementPaymentView("PAY-HC7-REFUNDED", Service, new Money(200m), PaymentStatus.Refunded, Cutoff.AddHours(-2), Cutoff.AddHours(-2), Cutoff.AddHours(-1), 4)
        };

        var discrepancies = ReconciliationComparer.Compare(Guid.NewGuid(), import, rows, payments);

        Assert.Equal(2, discrepancies.Length);
        Assert.All(discrepancies, d =>
        {
            Assert.Equal(DiscrepancyType.OutcomeMismatch, d.Type);
            Assert.Equal(BillerOutcome.Confirmed, d.BillerStatus);
            Assert.True(d.IsEvidenceComplete);
            Assert.Equal(DiscrepancyReviewState.PendingReview, d.ReviewState);
        });
    }

    [Fact]
    public void Compare_DetectsMissingFromPayLink_MissingFromSettlement_AmountMismatch_AndIncompleteEvidence()
    {
        var import = new SettlementImportResult(
            Guid.NewGuid(), BillerId, CairoDay, "chk-partial", IsComplete: false, IsVerified: true, Cutoff, 3);
        var rows = new[]
        {
            new SettlementRow("PAY-AMT", new Money(349m), BillerOutcome.Confirmed, Cutoff, "row-1"),
            new SettlementRow("PAY-ONLY-BILLER", new Money(150m), BillerOutcome.Confirmed, Cutoff, "row-2"),
            new SettlementRow("PAY-UNK", new Money(80m), BillerOutcome.Confirmed, Cutoff, "row-3")
        };
        var payments = new[]
        {
            new SettlementPaymentView("PAY-AMT", Service, new Money(350m), PaymentStatus.Completed, Cutoff.AddHours(-2), Cutoff.AddHours(-2), Cutoff.AddHours(-1), 3),
            new SettlementPaymentView("PAY-ONLY-PAYLINK", Service, new Money(90m), PaymentStatus.Completed, Cutoff.AddHours(-2), Cutoff.AddHours(-2), Cutoff.AddHours(-1), 3),
            new SettlementPaymentView("PAY-UNK", Service, new Money(80m), PaymentStatus.Unknown, Cutoff.AddHours(-2), Cutoff.AddHours(-2), null, 2)
        };

        var discrepancies = ReconciliationComparer.Compare(Guid.NewGuid(), import, rows, payments);

        Assert.Equal(4, discrepancies.Length);
        Assert.All(discrepancies, d => Assert.False(d.IsEvidenceComplete));

        var amt = Assert.Single(discrepancies, d => d.PaymentReference == "PAY-AMT");
        Assert.Equal(DiscrepancyType.AmountMismatch, amt.Type);
        Assert.Equal(350m, amt.PayLinkPrincipal!.Value.Amount);
        Assert.Equal(349m, amt.BillerPrincipal!.Value.Amount);

        var onlyBiller = Assert.Single(discrepancies, d => d.PaymentReference == "PAY-ONLY-BILLER");
        Assert.Equal(DiscrepancyType.MissingFromPayLink, onlyBiller.Type);
        Assert.Null(onlyBiller.PayLinkStatus);

        var onlyPayLink = Assert.Single(discrepancies, d => d.PaymentReference == "PAY-ONLY-PAYLINK");
        Assert.Equal(DiscrepancyType.MissingFromSettlement, onlyPayLink.Type);
        Assert.Null(onlyPayLink.BillerStatus);

        var unk = Assert.Single(discrepancies, d => d.PaymentReference == "PAY-UNK");
        Assert.Equal(DiscrepancyType.OutcomeMismatch, unk.Type);
    }

    private static SettlementImportResult CompleteImport() =>
        new(Guid.NewGuid(), BillerId, CairoDay, "chk-full", IsComplete: true, IsVerified: true, Cutoff, 1);
}
