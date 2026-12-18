using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

const string meter = "0088776655";
const string billReference = "TC-BILL-881";
const string amount = "42.50";

var builder = WebApplication.CreateBuilder(args);
var payments = new ConcurrentDictionary<string, StoredPayment>(StringComparer.Ordinal);
var app = builder.Build();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/v1/bills/{meterNumber}", (string meterNumber) =>
    meterNumber == meter
        ? Results.Ok(new { billRef = billReference, amount, currency = "EGP" })
        : Results.NotFound(new { status = "NOT_FOUND" }));
app.MapPost("/v1/payments", (PaymentRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.PaymentRef) || request.BillRef != billReference ||
        request.Amount != amount || request.Currency != "EGP")
        return Results.BadRequest(new { status = "INVALID_REQUEST" });

    var receipt = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request.PaymentRef)))[..12];
    var response = new PaymentResponse(request.PaymentRef, "PAID", amount, "EGP", $"TC-R-{receipt}");
    var stored = payments.GetOrAdd(request.PaymentRef, new StoredPayment(request, response));
    return stored.Request == request ? Results.Ok(stored.Response) : Results.Conflict();
});
app.MapGet("/v1/payments/{paymentRef}", (string paymentRef) =>
    payments.TryGetValue(paymentRef, out var stored)
        ? Results.Ok(stored.Response)
        : Results.NotFound(new { paymentRef, status = "NOT_FOUND" }));
MockSettlementFeed.Map(app, builder.Configuration, "TestCo", "TC");
app.Run();

internal sealed record PaymentRequest(string PaymentRef, string BillRef, string Amount, string Currency);
internal sealed record PaymentResponse(string PaymentRef, string Status, string Amount, string Currency,
    string ReceiptRef);
internal sealed record StoredPayment(PaymentRequest Request, PaymentResponse Response);
