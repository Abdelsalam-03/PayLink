using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

internal static class MockSettlementFeed
{
    internal static void Map(WebApplication app, IConfiguration configuration, string provider, string prefix)
    {
        var section = configuration.GetSection(provider);
        app.MapGet("/v1/settlements/{day}", IResult (HttpContext context, string day) =>
        {
            var token = section["SettlementToken"] ?? "local-mock-settlement-token";
            if (context.Request.Headers.Authorization.ToString() != $"Bearer {token}")
                return Results.Unauthorized();
            if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var cairoDay))
                return Results.BadRequest();

            var zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
            var start = TimeZoneInfo.ConvertTimeToUtc(cairoDay.ToDateTime(TimeOnly.MinValue), zone);
            var end = TimeZoneInfo.ConvertTimeToUtc(cairoDay.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
            var fixture = section["SettlementFixture"] ?? "Empty";
            if (fixture is not ("Empty" or "HC7Mismatch")) return Results.BadRequest();
            var rows = fixture == "HC7Mismatch"
                ? new[] { new
                {
                    rowId = $"{prefix}-HC7-ROW-001",
                    paymentRef = "PL-HC7-REFUNDED-001",
                    amount = "350.00",
                    currency = "EGP",
                    status = "CONFIRMED",
                    providerReceivedAtUtc = start.AddHours(12).ToString("O", CultureInfo.InvariantCulture)
                } }
                : [];
            var closed = section.GetValue("SettlementClosed", true);
            var count = section.GetValue("SettlementDeclaredRowCount", rows.Length);
            var fileId = $"{prefix}-{day}-FINAL-{section.GetValue("SettlementFileVersion", 1)}";
            var body = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 1,
                fileId,
                cairoDay = day,
                windowStartUtc = start.ToString("O", CultureInfo.InvariantCulture),
                windowEndUtc = end.ToString("O", CultureInfo.InvariantCulture),
                closed,
                rowCount = count,
                rows
            });
            context.Response.Headers["X-Content-SHA256"] = Convert.ToHexStringLower(SHA256.HashData(body));
            return Results.Bytes(body, "application/json");
        });
    }
}
