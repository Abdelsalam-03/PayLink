using System.Globalization;
using System.Xml;
using PayLink.Mock.AquaCo;

const string accountNo = "00004127";
const string invoiceNo = "AQ-INV-520";
const string quotedAmount = "150.00";
const string currency = "EGP";

var builder = WebApplication.CreateBuilder(args);
var settings = builder.Configuration.GetSection("AquaCo");
var scenario = settings["Scenario"] ?? "Success";
if (scenario is not ("Success" or "AboveBill"))
{
    throw new InvalidOperationException("AquaCo:Scenario must be Success or AboveBill.");
}

var delayMilliseconds = settings.GetValue("DelayMilliseconds", 3_000);
if (delayMilliseconds is < 0 or > 60_000)
{
    throw new InvalidOperationException("AquaCo:DelayMilliseconds must be between 0 and 60000.");
}
var faultMode = settings["FaultMode"] ?? "None";
if (faultMode is not ("None" or "Unavailable" or "Delay"))
{
    throw new InvalidOperationException("AquaCo:FaultMode must be None, Unavailable, or Delay.");
}
var faultDelay = settings.GetValue("FaultDelayMilliseconds", 12_000);
if (faultDelay is < 0 or > 60_000)
{
    throw new InvalidOperationException("AquaCo:FaultDelayMilliseconds must be between 0 and 60000.");
}

var dataDirectory = settings["DataDirectory"] ?? Path.Combine(Path.GetTempPath(), "paylink-aquaco");
builder.Services.AddSingleton(new PaymentStore(dataDirectory));
var app = builder.Build();
app.Use(async (context, next) =>
{
    if (faultMode == "Unavailable")
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return;
    }
    if (faultMode == "Delay") await Task.Delay(faultDelay, context.RequestAborted);
    await next(context);
});
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
MockSettlementFeed.Map(app, builder.Configuration, "AquaCo", "AQ");

app.MapPost("/soap", async Task<IResult> (HttpRequest request, PaymentStore store, CancellationToken ct) =>
{
    if (!string.Equals(request.ContentType?.Split(';')[0], "text/xml", StringComparison.OrdinalIgnoreCase))
    {
        return Fault("Expected text/xml.");
    }

    try
    {
        var operation = await SoapWire.ReadOperationAsync(request.Body, ct);
        if (SoapWire.Is(operation, "GetBill") && HasAction(request, "GetBill"))
        {
            await Task.Delay(delayMilliseconds, ct);
            return SoapWire.Read(operation!, "AccountNo") == accountNo
                ? Xml(SoapWire.Response("GetBill",
                    SoapWire.Field("InvoiceNo", invoiceNo),
                    SoapWire.Field("DueAmount", quotedAmount),
                    SoapWire.Field("Currency", currency)))
                : Xml(SoapWire.Response("GetBill", SoapWire.Field("ResultCode", "AQ-404")));
        }

        if (SoapWire.Is(operation, "PayBill") && HasAction(request, "PayBill"))
        {
            var payment = new AquaPayment(
                SoapWire.Read(operation!, "ClientTxnId") ?? string.Empty,
                SoapWire.Read(operation!, "InvoiceNo") ?? string.Empty,
                SoapWire.Read(operation!, "PaymentAmount") ?? string.Empty,
                SoapWire.Read(operation!, "Currency") ?? string.Empty);
            if (string.IsNullOrWhiteSpace(payment.ClientTxnId) || payment.InvoiceNo != invoiceNo ||
                payment.Currency != currency || !ValidAmount(payment.Amount, out var amount))
            {
                return Fault("Invalid payment request.");
            }

            var currentDue = scenario == "AboveBill" ? "125.00" : quotedAmount;
            var due = decimal.Parse(currentDue, CultureInfo.InvariantCulture);
            var outcome = amount > due
                ? new AquaOutcome("AQ-102", payment.Amount, currency, CurrentDueAmount: currentDue)
                : amount == due
                    ? new AquaOutcome("AQ-000", payment.Amount, currency,
                        ProviderTxnId: PaymentStore.ReceiptFor(payment.ClientTxnId))
                    : new AquaOutcome("AQ-201", payment.Amount, currency, CurrentDueAmount: currentDue);
            // The first reference is flushed before the delay and can never execute on a later replay.
            var stored = store.SaveOrRead(new StoredAttempt(payment, outcome));
            if (stored.Request != payment)
            {
                return Fault("Reference is bound to a different payment.", StatusCodes.Status409Conflict);
            }

            await Task.Delay(delayMilliseconds, ct);
            return Xml(OutcomeResponse("PayBill", payment.ClientTxnId, stored.Outcome));
        }

        if (SoapWire.Is(operation, "GetPaymentStatus") && HasAction(request, "GetPaymentStatus"))
        {
            var reference = SoapWire.Read(operation!, "ClientTxnId") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(reference))
            {
                return Fault("ClientTxnId is required.");
            }

            var stored = store.Find(reference);
            await Task.Delay(delayMilliseconds, ct);
            return stored is null
                ? Xml(SoapWire.Response("GetPaymentStatus",
                    SoapWire.Field("ClientTxnId", reference), SoapWire.Field("ResultCode", "AQ-404")))
                : Xml(OutcomeResponse("GetPaymentStatus", reference, stored.Outcome));
        }

        return Fault("Unknown SOAPAction or operation.");
    }
    catch (XmlException)
    {
        return Fault("Malformed XML.");
    }
});

app.Run();

static bool HasAction(HttpRequest request, string operation) =>
    request.Headers["SOAPAction"].ToString() == $"\"urn:paylink:aquaco:v1/{operation}\"";

static IResult Xml(string xml) => Results.Text(xml, "text/xml; charset=utf-8");

static IResult Fault(string detail, int status = StatusCodes.Status500InternalServerError) =>
    Results.Text(SoapWire.Fault(detail), "text/xml; charset=utf-8", statusCode: status);

static string OutcomeResponse(string operation, string reference, AquaOutcome outcome) =>
    SoapWire.Response(operation,
        SoapWire.Field("ClientTxnId", reference),
        SoapWire.Field("ResultCode", outcome.ResultCode),
        SoapWire.Field(outcome.ResultCode == "AQ-000" ? "PaidAmount" : "AttemptedAmount",
            outcome.AttemptedAmount),
        SoapWire.Field("Currency", outcome.Currency),
        SoapWire.Field("ProviderTxnId", outcome.ProviderTxnId),
        SoapWire.Field("CurrentDueAmount", outcome.CurrentDueAmount));

static bool ValidAmount(string text, out decimal amount) =>
    decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount) &&
    amount > 0 && text == amount.ToString("0.00", CultureInfo.InvariantCulture);
