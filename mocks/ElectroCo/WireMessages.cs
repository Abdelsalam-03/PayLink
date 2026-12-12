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
