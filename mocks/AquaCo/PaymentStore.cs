using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PayLink.Mock.AquaCo;

internal sealed record AquaPayment(string ClientTxnId, string InvoiceNo, string Amount, string Currency);
internal sealed record AquaOutcome(string ResultCode, string AttemptedAmount, string Currency,
    string? ProviderTxnId = null, string? CurrentDueAmount = null);
internal sealed record StoredAttempt(AquaPayment Request, AquaOutcome Outcome);

internal sealed class PaymentStore
{
    private readonly string directory;

    internal PaymentStore(string path) => directory = Directory.CreateDirectory(path).FullName;

    internal StoredAttempt? Find(string reference) => Read(PathFor(reference));

    internal StoredAttempt SaveOrRead(StoredAttempt attempt)
    {
        var path = PathFor(attempt.Request.ClientTxnId);
        if (Read(path) is { } stored)
        {
            return stored;
        }

        var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, attempt);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(temporary, path);
                return attempt;
            }
            catch (IOException) when (File.Exists(path))
            {
                return Read(path) ?? throw new IOException("The winning AquaCo attempt is missing.");
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static string ReceiptFor(string reference) => $"AQ-TXN-{Hash(reference)[..16]}";

    private string PathFor(string reference) => Path.Combine(directory, $"{Hash(reference)}.json");

    private static string Hash(string reference) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reference)));

    private static StoredAttempt? Read(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<StoredAttempt>(stream)
                ?? throw new JsonException("The stored AquaCo attempt is empty.");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }
}
