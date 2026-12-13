using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var faultMode = builder.Configuration["TopUpNet:FaultMode"] ?? "None";
if (faultMode is not ("None" or "Unavailable" or "Delay"))
{
    throw new InvalidOperationException("TopUpNet:FaultMode must be None, Unavailable, or Delay.");
}
var faultDelay = builder.Configuration.GetValue("TopUpNet:FaultDelayMilliseconds", 12_000);
if (faultDelay is < 0 or > 60_000)
{
    throw new InvalidOperationException("TopUpNet:FaultDelayMilliseconds must be between 0 and 60000.");
}
builder.Services.AddHttpClient();
builder.Services.AddSingleton<TopupStore>();
builder.Services.AddHostedService<CallbackWorker>();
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
MockSettlementFeed.Map(app, builder.Configuration, "TopUpNet", "TU");
app.MapPost("/v1/quotes", (QuoteRequest request, TopupStore store) =>
{
    if (string.IsNullOrWhiteSpace(request.Mobile) || !WireMoney.TryParse(request.Amount, request.Currency,
            out var amount))
    {
        return Results.BadRequest();
    }

    var quote = store.Quote(request.Mobile, amount);
    return Results.Ok(new
    {
        quoteRef = quote.Reference,
        amount = WireMoney.Format(amount),
        currency = "EGP",
        expiresAtUtc = quote.ExpiresAtUtc
    });
});
app.MapPost("/v1/topups", (TopupRequest request, TopupStore store) =>
{
    if (string.IsNullOrWhiteSpace(request.ClientRef) || string.IsNullOrWhiteSpace(request.QuoteRef) ||
        string.IsNullOrWhiteSpace(request.Mobile) ||
        !WireMoney.TryParse(request.Amount, request.Currency, out var amount))
    {
        return Results.BadRequest();
    }

    var result = store.Start(request.ClientRef, request.QuoteRef, request.Mobile, amount);
    return result.Kind switch
    {
        StartKind.Accepted => Results.Json(new
        {
            clientRef = request.ClientRef,
            providerRef = result.Attempt!.ProviderRef,
            status = "accepted",
            amount = request.Amount,
            currency = "EGP"
        }, statusCode: 202),
        StartKind.Conflict => Results.Conflict(),
        _ => Results.UnprocessableEntity()
    };
});
app.MapGet("/v1/topups/{clientRef}", (string clientRef, TopupStore store) =>
{
    var attempt = store.Get(clientRef);
    if (attempt is null)
    {
        return Results.Json(new { clientRef, status = "not_found" }, statusCode: 404);
    }

    var final = DateTimeOffset.UtcNow >= attempt.DueAtUtc;
    var status = final ? attempt.Outcome == "success" ? "success" : "failed" : "accepted";
    return Results.Ok(new
    {
        clientRef,
        providerRef = attempt.ProviderRef,
        status,
        amount = WireMoney.Format(attempt.Amount),
        currency = "EGP",
        failureCode = status == "failed" ? "FINAL_NO_TOPUP" : null
    });
});
app.Run();

internal sealed record QuoteRequest(string Mobile, string Amount, string Currency);
internal sealed record TopupRequest(string ClientRef, string QuoteRef, string Mobile, string Amount, string Currency);
internal sealed record Quote(string Reference, string Mobile, decimal Amount, DateTimeOffset ExpiresAtUtc);
internal sealed record Attempt(string ClientRef, string ProviderRef, string EventId, string QuoteRef,
    string Mobile, decimal Amount, string Outcome, DateTimeOffset DueAtUtc, bool Delivered);
internal enum StartKind { Accepted, InvalidQuote, Conflict }
internal sealed record StartResult(StartKind Kind, Attempt? Attempt);

internal static class WireMoney
{
    internal static string Format(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
    internal static bool TryParse(string? text, string? currency, out decimal value)
    {
        value = default;
        return currency == "EGP" && text is not null &&
            decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) &&
            value > 0 && text == Format(value);
    }
}

internal sealed class TopupStore(IConfiguration configuration)
{
    private readonly object gate = new();
    private readonly string directory = configuration["TopUpNet:DataDirectory"] ??
        Path.Combine(AppContext.BaseDirectory, "data");
    private readonly Dictionary<string, Quote> quotes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Attempt> attempts = new(StringComparer.Ordinal);
    private bool loaded;

    private void Load()
    {
        if (loaded) return;
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "attempts.json");
        if (File.Exists(path))
        {
            foreach (var attempt in JsonSerializer.Deserialize<Attempt[]>(File.ReadAllText(path)) ?? [])
            {
                attempts.Add(attempt.ClientRef, attempt);
            }
        }
        loaded = true;
    }

    private void Save()
    {
        var path = Path.Combine(directory, "attempts.json");
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(attempts.Values));
        File.Move(temporary, path, true);
    }

    internal Quote Quote(string mobile, decimal amount)
    {
        lock (gate)
        {
            Load();
            var duration = Math.Max(1, configuration.GetValue("TopUpNet:QuoteTtlSeconds", 600));
            var quote = new Quote("TU-Q-" + Guid.NewGuid().ToString("N"), mobile, amount,
                DateTimeOffset.UtcNow.AddSeconds(duration));
            quotes.Add(quote.Reference, quote);
            return quote;
        }
    }

    internal StartResult Start(string clientRef, string quoteRef, string mobile, decimal amount)
    {
        lock (gate)
        {
            Load();
            if (attempts.TryGetValue(clientRef, out var prior))
            {
                return new(prior.QuoteRef == quoteRef && prior.Mobile == mobile && prior.Amount == amount
                    ? StartKind.Accepted : StartKind.Conflict, prior);
            }

            if (!quotes.TryGetValue(quoteRef, out var quote) || quote.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
                quote.Mobile != mobile || quote.Amount != amount)
            {
                return new(StartKind.InvalidQuote, null);
            }

            var delay = Math.Max(0, configuration.GetValue("TopUpNet:CallbackDelayMilliseconds", 30_000));
            var outcome = configuration["TopUpNet:Outcome"] == "failed" ? "failed" : "success";
            var attempt = new Attempt(clientRef, "TU-TX-" + Guid.NewGuid().ToString("N"),
                "TU-EVT-" + Guid.NewGuid().ToString("N"), quoteRef, mobile, amount, outcome,
                DateTimeOffset.UtcNow.AddMilliseconds(delay), false);
            attempts.Add(clientRef, attempt);
            Save(); // Persist the scheduled final result before replying 202.
            return new(StartKind.Accepted, attempt);
        }
    }

    internal Attempt? Get(string clientRef)
    {
        lock (gate) { Load(); return attempts.GetValueOrDefault(clientRef); }
    }

    internal Attempt[] Due()
    {
        lock (gate) { Load(); return attempts.Values.Where(a => !a.Delivered && a.DueAtUtc <= DateTimeOffset.UtcNow).ToArray(); }
    }

    internal void Delivered(string clientRef)
    {
        lock (gate)
        {
            Load();
            if (attempts.TryGetValue(clientRef, out var attempt) && !attempt.Delivered)
            {
                attempts[clientRef] = attempt with { Delivered = true };
                Save();
            }
        }
    }
}

internal sealed class CallbackWorker(TopupStore store, IConfiguration configuration,
    IHttpClientFactory clients, ILogger<CallbackWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            foreach (var attempt in store.Due())
            {
                await DeliverAsync(attempt, stoppingToken);
            }

            await Task.Delay(Math.Max(10, configuration.GetValue("TopUpNet:WorkerIntervalMilliseconds", 250)),
                stoppingToken);
        }
    }

    private async Task DeliverAsync(Attempt attempt, CancellationToken cancellationToken)
    {
        if (configuration["TopUpNet:FaultMode"] == "Unavailable") return;
        var callbackUrl = configuration["TopUpNet:CallbackUrl"];
        var secret = configuration["TopUpNet:CallbackSecret"];
        if (!Uri.TryCreate(callbackUrl, UriKind.Absolute, out var url) ||
            url.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(secret))
        {
            return;
        }

        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            eventId = attempt.EventId,
            clientRef = attempt.ClientRef,
            providerRef = attempt.ProviderRef,
            status = attempt.Outcome,
            amount = WireMoney.Format(attempt.Amount),
            currency = "EGP",
            failureCode = attempt.Outcome == "failed" ? "FINAL_NO_TOPUP" : null
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signed = Encoding.UTF8.GetBytes(timestamp + "\n").Concat(body).ToArray();
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add("X-TopUpNet-Timestamp", timestamp);
        request.Headers.Add("X-TopUpNet-Signature", signature);
        try
        {
            using var response = await clients.CreateClient().SendAsync(request, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                store.Delivered(attempt.ClientRef);
            }
            else
            {
                logger.LogWarning("TopUpNet callback for {ClientRef} returned {StatusCode}; retrying",
                    attempt.ClientRef, (int)response.StatusCode);
            }
        }
        catch (HttpRequestException error)
        {
            logger.LogWarning(error, "TopUpNet callback delivery failed for {ClientRef}; retrying", attempt.ClientRef);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("TopUpNet callback timed out for {ClientRef}; retrying", attempt.ClientRef);
        }
    }
}
