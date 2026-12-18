using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Payments.Contracts.Queries;

public sealed record InquiryRequest(ActorContext Actor, ServiceKey Service, BillInputs Inputs, Beneficiary Beneficiary);

public sealed record GetPaymentQuery(ActorContext Actor, string PaymentReference);

public sealed record PaymentListFilter(
    Guid? PayerAccountId = null,
    PaymentStatus? Status = null,
    ServiceKey? Service = null,
    DateTimeOffset? CreatedFromUtc = null,
    DateTimeOffset? CreatedBeforeUtc = null);

// Order by CreatedAtUtc descending, then PaymentReference descending.
public sealed record ListPaymentsQuery(ActorContext Actor, PaymentListFilter Filter, PageRequest Page);

public sealed record PaymentHistoryQuery(ActorContext Actor, string PaymentReference);

// Use the same UTC cutoff for every page and order by PaymentReference ascending.
public sealed record SettlementPaymentsQuery(Guid BillerId, DateOnly CairoDay, DateTimeOffset CutoffUtc, PageRequest Page);
