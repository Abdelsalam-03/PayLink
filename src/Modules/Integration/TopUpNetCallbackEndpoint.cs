using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.Integration.Application;
using PayLink.Integration.Contracts;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration;

internal static class TopUpNetCallbackEndpoint
{
    private const int MaxBodyBytes = 65_536;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static IEndpointRouteBuilder MapTopUpNetCallback(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/v1/callbacks/topupnet", HandleAsync);
        return endpoints;
    }

    private static async Task<IResult> HandleAsync(HttpContext context, TopUpNetConfiguration configuration,
        ICallbackAcceptance handler, IClock clock, ILogger<TopUpNetCallbackHandler> logger)
    {
        if (configuration.Service is null || configuration.CallbackSecret is null)
        {
            return Results.NotFound();
        }

        byte[] body;
        try
        {
            await using var stream = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) != 0)
            {
                if (stream.Length + read > MaxBodyBytes)
                {
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                }

                await stream.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted);
            }

            body = stream.ToArray();
        }
        catch (IOException)
        {
            return Results.BadRequest();
        }

        var timestamp = context.Request.Headers["X-TopUpNet-Timestamp"].ToString();
        var signature = context.Request.Headers["X-TopUpNet-Signature"].ToString();
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            seconds.ToString(CultureInfo.InvariantCulture) != timestamp ||
            seconds is < -62135596800L or > 253402300799L ||
            Math.Abs((clock.UtcNow - DateTimeOffset.FromUnixTimeSeconds(seconds)).TotalSeconds) > 300 ||
            signature.Length != 64 || signature.Any(ch => !Uri.IsHexDigit(ch) || char.IsUpper(ch)))
        {
            return Results.Unauthorized();
        }

        var prefix = Encoding.UTF8.GetBytes(timestamp + "\n");
        var signed = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signed, 0);
        body.CopyTo(signed, prefix.Length);
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(configuration.CallbackSecret), signed);
        if (!CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(signature)))
        {
            return Results.Unauthorized();
        }

        CallbackWire? wire;
        try
        {
            wire = JsonSerializer.Deserialize<CallbackWire>(StrictUtf8.GetString(body),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        {
            return Results.BadRequest();
        }

        if (wire is null || !ValidIdentifier(wire.EventId) || !ValidIdentifier(wire.ClientRef) ||
            !ValidIdentifier(wire.ProviderRef) ||
            !TopUpNetAdapter.TryMoney(wire.Amount, wire.Currency, out var principal) ||
            wire.Status is not ("success" or "failed") ||
            wire.Status == "failed" && wire.FailureCode != "FINAL_NO_TOPUP" ||
            wire.Status == "success" && wire.FailureCode is not null)
        {
            return Results.BadRequest();
        }

        var callback = new TopUpNetCallback(wire.EventId!, wire.ClientRef!, wire.ProviderRef!,
            wire.Status == "success" ? BillerOutcome.Confirmed : BillerOutcome.Refused,
            principal, wire.FailureCode, Convert.ToHexStringLower(SHA256.HashData(body)));
        try
        {
            var decision = await handler.AcceptCallbackAsync(callback, context.RequestAborted);
            switch (decision)
            {
                case CallbackDecision.Accepted:
                    return Results.NoContent();
                case CallbackDecision.Duplicate:
                    logger.LogInformation("Duplicate TopUpNet callback {EventId} for {PaymentReference}",
                        callback.EventId, callback.ClientRef);
                    return Results.NoContent();
                case CallbackDecision.Conflict:
                    logger.LogWarning("Conflicting TopUpNet callback event ID {EventId}", callback.EventId);
                    return Results.Conflict();
                default:
                    return Results.UnprocessableEntity();
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(error, "TopUpNet callback persistence failed for event {EventId}", callback.EventId);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static bool ValidIdentifier(string? value) =>
        value is { Length: > 0 and <= 128 } && !string.IsNullOrWhiteSpace(value) &&
        value.All(ch => !char.IsControl(ch));

    private sealed record CallbackWire(string? EventId, string? ClientRef, string? ProviderRef,
        string? Status, string? Amount, string? Currency, string? FailureCode);
}
