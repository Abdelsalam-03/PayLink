using System.Collections.Immutable;
using System.Text.Json;
using PayLink.AccountsWallet.Contracts.DTOs;
using PayLink.Audit.Contracts.Queries;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;
using PayLink.Catalog.Contracts.DTOs;
using PayLink.Fees.Contracts.DTOs;
using PayLink.Fraud.Contracts.Queries;
using PayLink.Integration.Contracts.DTOs;
using PayLink.Notifications.Contracts.DTOs;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Reconciliation.Contracts.DTOs;

namespace PayLink.Testing.Fixtures;

/// <summary>Deterministic contract samples for a bill inquiry and a separate pending payment observation.</summary>
public static class ContractFixtures
{
    private const string PaymentReference = "pay-fixture-001";
    private const string SchemaVersion = "meter-v1";
    private const string CorrelationId = "fixture-correlation-001";
    private const string MeterNumber = "0012345678";
    private static readonly DateTimeOffset ObservedAtUtc = new(2026, 11, 16, 10, 30, 0, TimeSpan.Zero);
    private static readonly Guid CustomerId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid SupportId = Guid.Parse("10000000-0000-0000-0000-000000000002");
    private static readonly ServiceKey Service = new(
        Guid.Parse("20000000-0000-0000-0000-000000000001"),
        Guid.Parse("20000000-0000-0000-0000-000000000002"));
    private static readonly Money Principal = new(350.00m);
    private static readonly Money Fee = new(2.50m);
    private static readonly Money Total = new(352.50m);

    public static WalletSnapshot Wallet() => new(
        WalletId: Guid.Parse("30000000-0000-0000-0000-000000000001"),
        OwnerAccountId: CustomerId,
        Available: new Money(647.50m),
        Held: Total,
        Version: 2);

    public static AuditHistoryQuery AuditHistory() => new(
        Actor: new ActorContext(SupportId, ActorRole.Support, CorrelationId),
        Target: null,
        PaymentReference: PaymentReference,
        Page: new PageRequest(20));

    public static InputSchema MeterInputSchema() => new(Service, SchemaVersion,
        [new InputFieldDescriptor("meterNumber", "Meter number", BillInputKind.String, true,
            new InputFieldConstraints(MinimumLength: 10, MaximumLength: 10))]);

    public static FeeRuleSnapshot FixedFee() => new(
        RuleId: Guid.Parse("40000000-0000-0000-0000-000000000001"),
        Service: Service,
        Rule: new FixedFeeRule(Fee),
        IsActive: true,
        Version: 1);

    public static PreviewEligibilityQuery EligibilityPreview() => new(CustomerId, Principal, Total, ObservedAtUtc);

    public static OutcomeEvidence PendingBillerOutcome() => new(
        EvidenceId: Guid.Parse("50000000-0000-0000-0000-000000000001"),
        PaymentReference: PaymentReference,
        Service: Service,
        Outcome: BillerOutcome.Accepted,
        IsAuthoritative: false,
        Source: OutcomeSource.LiveResponse,
        ReceivedAtUtc: ObservedAtUtc,
        Principal: Principal,
        ExternalReference: "biller-fixture-001",
        ReasonCode: null,
        CorrelationId: CorrelationId);

    // A fixture for configuring the fake execution service's fresh claim path.
    public static ExecutionClaim NewlyAcquiredClaim(Guid? claimId = null, string paymentReference = PaymentReference)
    {
        var id = claimId ?? Guid.Parse("50000000-0000-0000-0000-000000000002");
        var authorization = new NewlyAcquiredExecutionClaim(id, paymentReference);
        return new ExecutionClaim(id, ExecutionClaimStatus.NewlyAcquired, authorization);
    }

    public static DeliverySnapshot PendingDelivery() => new(
        DeliveryId: Guid.Parse("60000000-0000-0000-0000-000000000001"),
        Reference: new DeliveryReference(DeliveryReferenceKind.Verification, "60000000-0000-0000-0000-000000000002"),
        Channel: NotificationChannel.Sms,
        State: DeliveryState.Pending,
        AttemptCount: 0,
        SafeFailureReason: null,
        LastAttemptAtUtc: null);

    public static PaymentQuote BillInquiryQuote() => new(
        Service: Service,
        BillReference: "bill-fixture-001",
        NormalizedInputs: new ValidatedInputs(SchemaVersion,
            ImmutableDictionary<string, BillInputValue>.Empty.Add("meterNumber",
                new BillInputValue(BillInputKind.String, JsonSerializer.SerializeToElement(MeterNumber)))),
        InquiryReference: "inquiry-fixture-001",
        Principal: Principal,
        Fee: Fee,
        Total: Total,
        PricingVersion: 1,
        CatalogVersion: 1,
        QuotedAtUtc: ObservedAtUtc,
        ExpiresAtUtc: null);

    public static DiscrepancyView SettlementAmountMismatch() => new(
        DiscrepancyId: Guid.Parse("70000000-0000-0000-0000-000000000001"),
        RunId: Guid.Parse("70000000-0000-0000-0000-000000000002"),
        PaymentReference: "pay-fixture-002",
        PayLinkStatus: PaymentStatus.Completed,
        PayLinkPrincipal: Principal,
        BillerStatus: BillerOutcome.Confirmed,
        BillerPrincipal: new Money(349.00m),
        Type: DiscrepancyType.AmountMismatch,
        EvidenceId: Guid.Parse("70000000-0000-0000-0000-000000000003"),
        IsEvidenceComplete: true,
        ReviewState: DiscrepancyReviewState.PendingReview);
}
