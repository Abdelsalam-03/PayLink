using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.BuildingBlocks.Contracts.Time;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Contracts.DTOs;

namespace PayLink.Integration.Infrastructure;

internal sealed class SettlementFileException(string message) : Exception(message);

internal sealed class SettlementDownloader(HttpClient client, IConfiguration configuration, IClock clock,
    ElectroCoV1Configuration electro, AquaCoConfiguration aqua, TopUpNetConfiguration topup)
{
    internal async Task<SettlementCandidate> DownloadAsync(ImportSettlementCommand command,
        CancellationToken cancellationToken)
    {
        var (name, address) = command.BillerId == electro.Service?.BillerId ? ("electroco", electro.BaseAddress) :
            command.BillerId == aqua.Service?.BillerId ? ("aquaco", aqua.BaseAddress) :
            command.BillerId == topup.Service?.BillerId ? ("topupnet", topup.BaseAddress) :
            throw new SettlementFileException("No configured settlement provider for the biller.");
        var section = configuration.GetSection($"PayLink:Integration:Billers:{name}");
        var source = section["SettlementSourceReference"] ?? "daily";
        if (command.SourceReference != source || address is null)
            throw new SettlementFileException("Unknown settlement source reference.");
        var token = section["SettlementToken"];
        if (string.IsNullOrWhiteSpace(token))
            throw new SettlementFileException("Settlement credential is not configured.");

        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(address, $"v1/settlements/{command.CairoDay:yyyy-MM-dd}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (name == "electroco" && electro.ApiVersion == 2)
            await ElectroCoV2Signer.SignAsync(request, electro.SigningKey!, clock.UtcNow, cancellationToken);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentType?.MediaType != "application/json")
            throw new SettlementFileException($"Settlement download returned HTTP {(int)response.StatusCode}.");
        await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, deadline.Token);
        var bytes = await response.Content.ReadAsByteArrayAsync(deadline.Token);
        var declaredChecksum = response.Headers.TryGetValues("X-Content-SHA256", out var values) &&
            values.Count() == 1 ? values.Single() : null;
        return SettlementFileParser.Parse(command, bytes, declaredChecksum, clock.UtcNow);
    }
}

internal static class SettlementFileParser
{
    internal static SettlementCandidate Parse(ImportSettlementCommand command, byte[] bytes,
        string? declaredChecksum, DateTimeOffset receivedAtUtc)
    {
        var checksum = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (declaredChecksum is null || declaredChecksum.Length != 64 ||
            !string.Equals(checksum, declaredChecksum, StringComparison.Ordinal))
            throw new SettlementFileException("Settlement checksum mismatch or missing checksum.");

        try
        {
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            if (root.GetProperty("schemaVersion").GetInt32() != 1)
                throw new SettlementFileException("Unsupported settlement schema version.");
            var fileId = Text(root, "fileId");
            var day = DateOnly.ParseExact(Text(root, "cairoDay"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (day != command.CairoDay) throw new SettlementFileException("Settlement day mismatch.");
            var start = Utc(root, "windowStartUtc");
            var end = Utc(root, "windowEndUtc");
            if (end <= start) throw new SettlementFileException("Settlement window is invalid.");
            var closed = root.GetProperty("closed").GetBoolean();
            var declaredCount = root.GetProperty("rowCount").GetInt32();
            if (declaredCount < 0) throw new SettlementFileException("Settlement row count is invalid.");
            var rowsElement = root.GetProperty("rows");
            if (rowsElement.ValueKind != JsonValueKind.Array)
                throw new SettlementFileException("Settlement rows must be an array.");
            var rows = new List<SettlementRow>();
            var rowIds = new HashSet<string>(StringComparer.Ordinal);
            var references = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rowsElement.EnumerateArray())
            {
                var rowId = Text(row, "rowId");
                var reference = Text(row, "paymentRef");
                if (!rowIds.Add(rowId) || !references.Add(reference))
                    throw new SettlementFileException("Duplicate settlement row identity or payment reference.");
                var amount = Text(row, "amount");
                if (Text(row, "currency") != "EGP" ||
                    !decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                        out var principal) || principal <= 0 ||
                    amount != principal.ToString("0.00", CultureInfo.InvariantCulture))
                    throw new SettlementFileException("Settlement amount or currency is invalid.");
                var outcome = Text(row, "status") switch
                {
                    "CONFIRMED" => BillerOutcome.Confirmed,
                    "REFUSED_FINAL" => BillerOutcome.Refused,
                    _ => throw new SettlementFileException("Settlement row has an unsupported outcome.")
                };
                var received = Utc(row, "providerReceivedAtUtc");
                if (received < start || received >= end)
                    throw new SettlementFileException("Settlement row is outside the declared period.");
                rows.Add(new SettlementRow(reference, new Money(principal), outcome, received, rowId));
            }

            if (declaredCount < rows.Count)
                throw new SettlementFileException("Settlement row count is smaller than the supplied rows.");
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
            var expectedStart = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(
                day.ToDateTime(TimeOnly.MinValue), zone));
            var expectedEnd = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(
                day.AddDays(1).ToDateTime(TimeOnly.MinValue), zone));
            var complete = closed && declaredCount == rows.Count &&
                start == expectedStart && end == expectedEnd;
            var imported = new SettlementImportResult(Guid.NewGuid(), command.BillerId, day, checksum,
                complete, IsVerified: true, receivedAtUtc, rows.Count);
            return new SettlementCandidate(imported, command.SourceReference, fileId, rows);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException or
            InvalidOperationException or ArgumentOutOfRangeException)
        {
            throw new SettlementFileException("Settlement file has an invalid shape or value.");
        }
    }

    private static string Text(JsonElement element, string property)
    {
        var value = element.GetProperty(property).GetString();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256)
            throw new SettlementFileException($"Settlement {property} is missing or too long.");
        return value;
    }

    private static DateTimeOffset Utc(JsonElement element, string property)
    {
        var raw = Text(element, property);
        if (!raw.EndsWith('Z') || !DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var value) || value.Offset != TimeSpan.Zero)
            throw new SettlementFileException($"Settlement {property} must be UTC.");
        return value;
    }
}
