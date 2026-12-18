using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Payments.Contracts.Commands;
using PayLink.Payments.Contracts.DTOs;
using PayLink.Payments.Contracts.Queries;

namespace PayLink.Payments.Contracts.Interfaces;

public interface IPaymentsApi
{
    Task<Result<PaymentQuote>> InquireBillAsync(
        InquiryRequest request, CancellationToken cancellationToken = default);

    Task<Result<PaymentResult>> ConfirmPaymentAsync(
        ConfirmRequest request, CancellationToken cancellationToken = default);

    Task<Result<PaymentSnapshot>> GetPaymentAsync(
        GetPaymentQuery query, CancellationToken cancellationToken = default);

    Task<Result<Page<PaymentSummary>>> ListPaymentsAsync(
        ListPaymentsQuery query, CancellationToken cancellationToken = default);

    Task<Result<PaymentHistory>> GetPaymentHistoryAsync(
        PaymentHistoryQuery query, CancellationToken cancellationToken = default);

    Task<Result<Page<SettlementPaymentView>>> ListSettlementPaymentsAsync(
        SettlementPaymentsQuery query, CancellationToken cancellationToken = default);

    Task<Result<PaymentResult>> ResolveUnknownAsync(
        ResolveUnknownRequest request, CancellationToken cancellationToken = default);
}
