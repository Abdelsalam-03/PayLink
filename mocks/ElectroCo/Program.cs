using System.Globalization;
using PayLink.Mock.ElectroCo;

const string testMeterNumber = "0012345678";
const string billReference = "EC-BILL-2047";
const string billAmount = "350.00";
const string currency = "EGP";

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration.GetSection("ElectroCo");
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

app.Run();

static bool TryParseAmount(string? wireAmount) =>
    decimal.TryParse(wireAmount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) &&
    amount > 0 && wireAmount == amount.ToString("0.00", CultureInfo.InvariantCulture);
