using System.Globalization;
using PayLink.Mock.ElectroCo;

const string testMeterNumber = "0012345678";
const string billReference = "EC-BILL-2047";
const string billAmount = "350.00";
const long billPiasters = 35_000;
const string currency = "EGP";

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration.GetSection("ElectroCo");
var apiVersion = configuration.GetValue("ApiVersion", 1);
if (apiVersion is not (1 or 2))
    throw new InvalidOperationException("ElectroCo:ApiVersion must be 1 or 2.");
var signingKey = configuration["SigningKey"];
if (apiVersion == 2 && (string.IsNullOrWhiteSpace(signingKey) ||
    System.Text.Encoding.UTF8.GetByteCount(signingKey) < 16))
    throw new InvalidOperationException("ElectroCo:SigningKey must contain at least 16 UTF-8 bytes for v2.");
var scenarioName = configuration["Scenario"] ?? nameof(ElectroCoScenario.Success);
if (!Enum.TryParse<ElectroCoScenario>(scenarioName, ignoreCase: true, out var scenario) || !Enum.IsDefined(scenario))
{
    throw new InvalidOperationException("ElectroCo:Scenario must be Success, Refusal, or DelayedSuccess.");
}

var delayMilliseconds = configuration.GetValue("DelayMilliseconds", 12_000);
ArgumentOutOfRangeException.ThrowIfNegative(delayMilliseconds);
var faultMode = configuration["FaultMode"] ?? "None";
if (faultMode is not ("None" or "Unavailable" or "Delay"))
{
    throw new InvalidOperationException("ElectroCo:FaultMode must be None, Unavailable, or Delay.");
}
var faultDelay = configuration.GetValue("FaultDelayMilliseconds", 12_000);
if (faultDelay is < 0 or > 60_000)
{
    throw new InvalidOperationException("ElectroCo:FaultDelayMilliseconds must be between 0 and 60000.");
}
var paymentDirectory = configuration["DataDirectory"] ?? Path.Combine(Path.GetTempPath(), "paylink-electroco");
builder.Services.AddSingleton(new PaymentStore(paymentDirectory));

var app = builder.Build();
app.Use(async (context, next) =>
{
    if (apiVersion == 2)
    {
        if (!await MockV2Signature.VerifyAsync(context.Request, signingKey!, context.RequestAborted))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        if (context.Request.Path.StartsWithSegments("/v1/bills") ||
            context.Request.Path.StartsWithSegments("/v1/payments"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
    }
    await next(context);
});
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
MockSettlementFeed.Map(app, builder.Configuration, "ElectroCo", "EC");

app.MapGet("/v1/bills/{meterNumber}", IResult (string meterNumber) =>
    meterNumber == testMeterNumber
        ? Results.Ok(new BillResponse(billReference, billAmount, currency))
        : Results.NotFound(new { status = "NOT_FOUND" }));

app.MapPost("/v1/payments", async Task<IResult> (PaymentRequest request, PaymentStore store, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.PaymentRef) || string.IsNullOrWhiteSpace(request.BillRef) ||
        request.Currency != currency || !TryParseAmount(request.Amount))
    {
        return Results.BadRequest(new { status = "INVALID_REQUEST" });
    }

    var reasonCode = request.BillRef != billReference ? "INVALID_BILL" :
        request.Amount != billAmount ? "AMOUNT_MISMATCH" :
        scenario == ElectroCoScenario.Refusal ? "DECLINED" : null;
    var response = reasonCode is null
        ? new PaymentResponse(request.PaymentRef, "PAID", request.Amount, currency, PaymentStore.ReceiptFor(request.PaymentRef))
        : new PaymentResponse(request.PaymentRef, "REFUSED_FINAL", request.Amount, currency, ReasonCode: reasonCode);

    var stored = store.SaveOrRead(new StoredPayment(request, response));
    if (stored.Request != request)
    {
        return Results.Conflict(new { request.PaymentRef, status = "CONFLICT" });
    }

    if (stored.Response.Status == "REFUSED_FINAL")
    {
        return Results.UnprocessableEntity(stored.Response);
    }

    if (scenario == ElectroCoScenario.DelayedSuccess)
    {
        // Status can report the saved payment even if the caller times out while waiting for this reply.
        await Task.Delay(delayMilliseconds, cancellationToken);
    }

    return Results.Ok(stored.Response);
});

app.MapGet("/v1/payments/{paymentRef}", IResult (string paymentRef, PaymentStore store) =>
{
    var payment = store.Find(paymentRef);
    return payment is null
        ? Results.NotFound(new { paymentRef, status = "NOT_FOUND" })
        : Results.Ok(payment.Response);
});

app.MapGet("/v2/invoices/{meterNumber}", IResult (string meterNumber) =>
    apiVersion != 2 ? Results.NotFound() : meterNumber == testMeterNumber
        ? Results.Ok(new V2InvoiceResponse(billReference, billPiasters, currency))
        : Results.NotFound(new { state = "NOT_FOUND" }));

app.MapPost("/v2/charges", async Task<IResult> (V2ChargeRequest request, PaymentStore store,
    CancellationToken cancellationToken) =>
{
    if (apiVersion != 2) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(request.ClientTxnId) || string.IsNullOrWhiteSpace(request.InvoiceId) ||
        request.ChargePiasters <= 0 || request.Currency != currency)
        return Results.BadRequest(new { state = "INVALID_REQUEST" });

    var amount = (request.ChargePiasters / 100m).ToString("0.00", CultureInfo.InvariantCulture);
    var internalRequest = new PaymentRequest(request.ClientTxnId, request.InvoiceId, amount, currency);
    var reasonCode = request.InvoiceId != billReference ? "INVALID_BILL" :
        request.ChargePiasters != billPiasters ? "AMOUNT_MISMATCH" :
        scenario == ElectroCoScenario.Refusal ? "DECLINED" : null;
    var response = reasonCode is null
        ? new PaymentResponse(request.ClientTxnId, "PAID", amount, currency,
            PaymentStore.ReceiptFor(request.ClientTxnId))
        : new PaymentResponse(request.ClientTxnId, "REFUSED_FINAL", amount, currency,
            ReasonCode: reasonCode);
    var stored = store.SaveOrRead(new StoredPayment(internalRequest, response));
    if (stored.Request != internalRequest)
        return Results.Conflict(new { request.ClientTxnId, state = "CONFLICT" });

    var wire = ToV2(stored.Response);
    if (stored.Response.Status == "REFUSED_FINAL") return Results.UnprocessableEntity(wire);
    if (scenario == ElectroCoScenario.DelayedSuccess)
        await Task.Delay(delayMilliseconds, cancellationToken);
    return Results.Ok(wire);
});

app.MapGet("/v2/charges/{clientTxnId}", IResult (string clientTxnId, PaymentStore store) =>
{
    if (apiVersion != 2) return Results.NotFound();
    var payment = store.Find(clientTxnId);
    return payment is null
        ? Results.NotFound(new { clientTxnId, state = "NOT_FOUND" })
        : Results.Ok(ToV2(payment.Response));
});

app.Run();

static bool TryParseAmount(string? wireAmount) =>
    decimal.TryParse(wireAmount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) &&
    amount > 0 && wireAmount == amount.ToString("0.00", CultureInfo.InvariantCulture);

static V2ChargeResponse ToV2(PaymentResponse response) =>
    new(response.PaymentRef, response.Status == "PAID" ? "SETTLED" : "REJECTED_FINAL",
        checked((long)(decimal.Parse(response.Amount, CultureInfo.InvariantCulture) * 100m)),
        response.Currency, response.ReceiptRef, response.ReasonCode);
