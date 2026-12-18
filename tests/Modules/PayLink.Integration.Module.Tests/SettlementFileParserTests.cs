using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using PayLink.BuildingBlocks.Contracts.Common;
using PayLink.Integration.Contracts.Commands;
using PayLink.Integration.Infrastructure;

namespace PayLink.Integration.Module.Tests;

public sealed class SettlementFileParserTests
{
    private static readonly Guid BillerId = Guid.Parse("7af5e413-6407-4125-b701-d44f427b4f70");
    private static readonly DateOnly Day = new(2026, 12, 9);
    private static readonly ImportSettlementCommand Command = new(BillerId, Day, "daily", "settlement-test");

    [Fact]
    public void Verified_closed_file_normalizes_rows_and_full_Cairo_day()
    {
        var (body, checksum) = File();
        var imported = SettlementFileParser.Parse(Command, body, checksum, DateTimeOffset.UtcNow);

        Assert.True(imported.Import.IsVerified);
        Assert.True(imported.Import.IsComplete);
        Assert.Equal(1, imported.Import.RowCount);
        Assert.Equal("PL-HC7-REFUNDED-001", imported.Rows[0].PaymentReference);
        Assert.Equal(new Money(350m), imported.Rows[0].Principal);
        Assert.Equal(BillerOutcome.Confirmed, imported.Rows[0].Outcome);
        Assert.Equal("EC-HC7-ROW-001", imported.Rows[0].SourceRowId);
    }

    [Fact]
    public void Verified_partial_file_is_incomplete_and_has_no_negative_evidence()
    {
        var (body, checksum) = File(closed: false, declaredCount: 2);
        var imported = SettlementFileParser.Parse(Command, body, checksum, DateTimeOffset.UtcNow);

        Assert.True(imported.Import.IsVerified);
        Assert.False(imported.Import.IsComplete);
        Assert.Single(imported.Rows);
        // Importing rows does not generate a refusal for a reference absent from the file.
    }

    [Fact]
    public void Bad_checksum_and_duplicate_payment_reference_are_rejected()
    {
        var (body, _) = File();
        Assert.Throws<SettlementFileException>(() => SettlementFileParser.Parse(Command, body,
            new string('0', 64), DateTimeOffset.UtcNow));
        var (duplicates, checksum) = File(duplicate: true);
        Assert.Throws<SettlementFileException>(() => SettlementFileParser.Parse(Command, duplicates,
            checksum, DateTimeOffset.UtcNow));
    }

    internal static (byte[] Body, string Checksum) File(bool closed = true, int? declaredCount = null,
        bool duplicate = false, bool secondRow = false,
        string fileId = "EC-2026-12-09-FINAL-1")
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        var start = TimeZoneInfo.ConvertTimeToUtc(Day.ToDateTime(TimeOnly.MinValue), zone);
        var end = TimeZoneInfo.ConvertTimeToUtc(Day.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
        var first = new
        {
            rowId = "EC-HC7-ROW-001",
            paymentRef = "PL-HC7-REFUNDED-001",
            amount = "350.00",
            currency = "EGP",
            status = "CONFIRMED",
            providerReceivedAtUtc = start.AddHours(12).ToString("O", CultureInfo.InvariantCulture)
        };
        var second = new
        {
            rowId = "EC-HC7-ROW-002",
            paymentRef = "PL-SETTLEMENT-002",
            amount = "120.00",
            currency = "EGP",
            status = "CONFIRMED",
            providerReceivedAtUtc = start.AddHours(13).ToString("O", CultureInfo.InvariantCulture)
        };
        var rows = duplicate ? new[] { first, first } : secondRow ? new[] { first, second } : new[] { first };
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            fileId,
            cairoDay = Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            windowStartUtc = start.ToString("O", CultureInfo.InvariantCulture),
            windowEndUtc = end.ToString("O", CultureInfo.InvariantCulture),
            closed,
            rowCount = declaredCount ?? rows.Length,
            rows
        });
        return (body, Convert.ToHexStringLower(SHA256.HashData(body)));
    }
}
