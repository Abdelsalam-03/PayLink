using System.Text.Json.Serialization;

namespace PayLink.Mock.ElectroCo;

internal enum ElectroCoScenario
{
    Success,
    Refusal,
    DelayedSuccess
}

internal sealed record BillResponse(string BillRef, string Amount, string Currency);

internal sealed record PaymentRequest(string PaymentRef, string BillRef, string Amount, string Currency);

internal sealed record PaymentResponse(
    string PaymentRef,
    string Status,
    string Amount,
    string Currency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReceiptRef = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null);

internal sealed record StoredPayment(PaymentRequest Request, PaymentResponse Response);

internal sealed record V2InvoiceResponse(string InvoiceId, long DuePiasters, string Currency);

internal sealed record V2ChargeRequest(string ClientTxnId, string InvoiceId, long ChargePiasters,
    string Currency);

internal sealed record V2ChargeResponse(string ClientTxnId, string State, long ChargedPiasters,
    string Currency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProviderTxnId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DeclineCode = null);
